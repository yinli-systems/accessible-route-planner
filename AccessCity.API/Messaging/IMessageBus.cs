namespace AccessCity.API.Messaging;

public abstract record IntegrationEvent
{
    public Guid Id { get; } = Guid.NewGuid();
    public DateTime CreatedAt { get; } = DateTime.UtcNow;
}

public interface IKeyedIntegrationEvent
{
    string PartitionKey { get; }
}

public interface IMessageBus
{
    Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : IntegrationEvent;

    /// <summary>
    /// Registers a handler and keeps the subscription task alive until the
    /// supplied cancellation token is cancelled. Hosted consumers can await
    /// this task so shutdown drains the consumer lifecycle deterministically.
    /// </summary>
    Task SubscribeAsync<T>(Func<T, Task> handler, CancellationToken cancellationToken = default) where T : IntegrationEvent;
}
