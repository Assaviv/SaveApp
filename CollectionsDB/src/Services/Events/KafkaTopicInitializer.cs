using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Creates the events topic with its partition count. If a send got there first, the broker already made the topic with
/// one partition, so an existing topic is grown to the count (safe: consumers don't rely on order).
/// Runs in the background and retries while Kafka is down, so it never blocks startup.
/// </summary>
public sealed class KafkaTopicInitializer(
    IConfiguration configuration,
    IOptions<EventsOptions> options,
    ILogger<KafkaTopicInitializer> logger) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var servers = configuration.GetConnectionString("kafka");
        if (string.IsNullOrEmpty(servers)) return;
        var topic = new TopicSpecification { Name = options.Value.Topic, NumPartitions = options.Value.Partitions, ReplicationFactor = 1 };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = servers }).Build();
                await admin.CreateTopicsAsync([topic], new CreateTopicsOptions { RequestTimeout = RetryDelay });
                logger.LogInformation("Created Kafka topic {Topic} with {Partitions} partitions", topic.Name, topic.NumPartitions);
                return;
            }
            catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code is ErrorCode.TopicAlreadyExists))
            {
                if (await TryGrowAsync(servers, topic)) return;
            }
            catch (Exception e)
            {
                logger.LogWarning("Could not create Kafka topic {Topic} yet ({Error}); retrying in {Delay}", topic.Name, e.Message, RetryDelay);
            }
            await Task.Delay(RetryDelay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    private async Task<bool> TryGrowAsync(string servers, TopicSpecification topic)
    {
        try
        {
            using var admin = new AdminClientBuilder(new AdminClientConfig { BootstrapServers = servers }).Build();
            var partitions = admin.GetMetadata(topic.Name, RetryDelay).Topics.Single().Partitions.Count;
            if (partitions == 0) return false;                 // not known to the broker yet: try again
            if (partitions < topic.NumPartitions)
            {
                await admin.CreatePartitionsAsync([new PartitionsSpecification { Topic = topic.Name, IncreaseTo = topic.NumPartitions }]);
                logger.LogInformation("Grew Kafka topic {Topic} from {Old} to {Partitions} partitions", topic.Name, partitions, topic.NumPartitions);
            }
            return true;
        }
        catch (KafkaException e)
        {
            logger.LogWarning("Could not check the partitions of Kafka topic {Topic} yet ({Error}); retrying in {Delay}", topic.Name, e.Message, RetryDelay);
            return false;
        }
    }
}
