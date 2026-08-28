using System.Collections.Concurrent;

namespace AccessCity.API.Messaging;

public class InMemoryMessageBus : IMessageBus
{
    private readonly ConcurrentDictionary<Type, List<Func<IntegrationEvent, Task>>> _handlers = new();
    private readonly ConcurrentDictionary<Type, Queue<IntegrationEvent>> _pending = new();
    private readonly object _gate = new();

    public async Task PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : IntegrationEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        List<Func<IntegrationEvent, Task>> handlers;
        lock (_gate)
        {
            if (!_handlers.TryGetValue(typeof(T), out var registered) || registered.Count == 0)
            {
                var queue = _pending.GetOrAdd(typeof(T), _ => new Queue<IntegrationEvent>());
                queue.Enqueue(@event);
                return;
            }

            handlers = registered.ToList();
        }

        // Keep the in-memory adapter's lifecycle semantics aligned with Kafka:
        // publishing is complete only after every handler has observed the event.
        // Fire-and-forget callbacks could outlive a stopping host and lose a
        // pending route job before its durable state was written.
        var deliveries = handlers
            .Select(handler => Task.Run(() => handler(@event), CancellationToken.None))
            .ToArray();
        await Task.WhenAll(deliveries);
    }

    public async Task SubscribeAsync<T>(Func<T, Task> handler, CancellationToken cancellationToken = default) where T : IntegrationEvent
    {
        cancellationToken.ThrowIfCancellationRequested();

        Func<IntegrationEvent, Task> registeredHandler = e => handler((T)e);
        List<IntegrationEvent> replay;
        lock (_gate)
        {
            var handlers = _handlers.GetOrAdd(typeof(T), _ => new List<Func<IntegrationEvent, Task>>());
            handlers.Add(registeredHandler);

            replay = new List<IntegrationEvent>();
            if (_pending.TryGetValue(typeof(T), out var queue))
            {
                while (queue.Count > 0)
                {
                    replay.Add(queue.Dequeue());
                }
            }
        }

        foreach (var @event in replay)
        {
            await Task.Run(() => handler((T)@event), CancellationToken.None);
        }

        try
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A subscription ends normally when its host is stopping.
        }
        finally
        {
            lock (_gate)
            {
                if (_handlers.TryGetValue(typeof(T), out var handlers))
                {
                    handlers.Remove(registeredHandler);
                    if (handlers.Count == 0)
                    {
                        _handlers.TryRemove(typeof(T), out _);
                    }
                }
            }
        }
    }
}
