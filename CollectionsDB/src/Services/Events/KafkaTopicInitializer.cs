using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Options;

namespace CollectionsDB.Services.Events;

/// <summary>
/// Creates the events topic with its partition count (broker auto-create would make one partition).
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
            catch (CreateTopicsException e) when (e.Results.All(r => r.Error.Code is ErrorCode.NoError or ErrorCode.TopicAlreadyExists))
            {
                return;
            }
            catch (Exception e)
            {
                logger.LogWarning("Could not create Kafka topic {Topic} yet ({Error}); retrying in {Delay}", topic.Name, e.Message, RetryDelay);
            }
            await Task.Delay(RetryDelay, stoppingToken).ContinueWith(_ => { }, CancellationToken.None);
        }
    }
}
