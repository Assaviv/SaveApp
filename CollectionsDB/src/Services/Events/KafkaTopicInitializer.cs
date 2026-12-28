using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Creates the events topic with its partition count and size limit (the broker's default refuses events over 1 MB). If a send got there first, the broker already made the topic with
/// one partition, so an existing topic gets both settings too (growing is safe: consumers don't rely on order).
/// Runs in the background and retries while Kafka is down, so it never blocks startup.
/// </summary>
public sealed class KafkaTopicInitializer(
    IConfiguration configuration,
    IOptions<EventsOptions> options,
    ILogger<KafkaTopicInitializer> logger) : BackgroundService
{
    private const string MaxMessageBytes = "max.message.bytes";
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var servers = configuration.GetConnectionString("kafka");
        if (string.IsNullOrEmpty(servers)) return;
        var topic = new TopicSpecification { Name = options.Value.Topic, NumPartitions = options.Value.Partitions, ReplicationFactor = 1,
            Configs = new() { [MaxMessageBytes] = options.Value.MaxMessageBytes.ToString() } };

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
                if (await TryUpdateAsync(servers, topic)) return;
            }
            catch (Exception e)
            {
                logger.LogWarning("Could not create Kafka topic {Topic} yet ({Error}); retrying in {Delay}", topic.Name, e.Message, RetryDelay);
            }
            await Task.Delay(RetryDelay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }

    private async Task<bool> TryUpdateAsync(string servers, TopicSpecification topic)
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
            await admin.IncrementalAlterConfigsAsync(new()
            {
                [new ConfigResource { Type = ResourceType.Topic, Name = topic.Name }] =
                    [new ConfigEntry { Name = MaxMessageBytes, Value = topic.Configs[MaxMessageBytes], IncrementalOperation = AlterConfigOpType.Set }]
            });
            return true;
        }
        catch (KafkaException e)
        {
            logger.LogWarning("Could not update Kafka topic {Topic} yet ({Error}); retrying in {Delay}", topic.Name, e.Message, RetryDelay);
            return false;
        }
    }
}
