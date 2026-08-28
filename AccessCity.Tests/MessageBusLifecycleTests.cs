using AccessCity.API.Messaging;
using AccessCity.API.Models;
using AccessCity.API.Services;
using AccessCity.API.Services.Background;
using AccessCity.API.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

public sealed class MessageBusLifecycleTests
{
    [Fact]
    public async Task InMemorySubscription_RemainsLive_AndCompletesNormallyOnCancellation()
    {
        var bus = new InMemoryMessageBus();
        using var cancellation = new CancellationTokenSource();
        var handled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var subscription = bus.SubscribeAsync<RouteJobRequestedEvent>(
            _ =>
            {
                handled.TrySetResult(true);
                return Task.CompletedTask;
            },
            cancellation.Token);

        Assert.False(subscription.IsCompleted);

        await bus.PublishAsync(
            new RouteJobRequestedEvent(
                "lifecycle-test",
                new RouteRequest
                {
                    Start = new Coordinate(-1.89, 52.48),
                    End = new Coordinate(-1.88, 52.49)
                },
                DateTime.UtcNow),
            CancellationToken.None);

        await handled.Task.WaitAsync(TimeSpan.FromSeconds(1));
        cancellation.Cancel();

        await subscription.WaitAsync(TimeSpan.FromSeconds(1));
        Assert.True(subscription.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task RouteJobBackgroundService_StopsWithItsSubscription()
    {
        var service = new RouteJobBackgroundService(
            new InMemoryMessageBus(),
            new NoOpRouteJobService(),
            NullLogger<RouteJobBackgroundService>.Instance);

        await service.StartAsync(CancellationToken.None);
        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await service.StopAsync(stopTimeout.Token);
    }

    [Fact]
    public async Task InMemorySubscription_UnregistersAfterCancellation()
    {
        var bus = new InMemoryMessageBus();
        using var cancellation = new CancellationTokenSource();
        var invoked = 0;
        var subscription = bus.SubscribeAsync<RouteJobRequestedEvent>(
            _ =>
            {
                Interlocked.Increment(ref invoked);
                return Task.CompletedTask;
            },
            cancellation.Token);

        cancellation.Cancel();
        await subscription.WaitAsync(TimeSpan.FromSeconds(1));

        await bus.PublishAsync(
            new RouteJobRequestedEvent(
                "after-cancel",
                new RouteRequest
                {
                    Start = new Coordinate(-1.89, 52.48),
                    End = new Coordinate(-1.88, 52.49)
                },
                DateTime.UtcNow),
            CancellationToken.None);
        await Task.Delay(50);

        Assert.Equal(0, Volatile.Read(ref invoked));
    }

    [Fact]
    public async Task InMemoryPublish_CompletesOnlyAfterHandlerFinishes()
    {
        var bus = new InMemoryMessageBus();
        using var cancellation = new CancellationTokenSource();
        var handlerStarted = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseHandler = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        var subscription = bus.SubscribeAsync<RouteJobRequestedEvent>(async _ =>
        {
            handlerStarted.TrySetResult(true);
            await releaseHandler.Task;
        }, cancellation.Token);

        var publish = bus.PublishAsync(
            new RouteJobRequestedEvent(
                "awaited-publish",
                new RouteRequest
                {
                    Start = new Coordinate(-1.89, 52.48),
                    End = new Coordinate(-1.88, 52.49)
                },
            DateTime.UtcNow),
            CancellationToken.None);

        await handlerStarted.Task.WaitAsync(TimeSpan.FromSeconds(1));
        await Task.Delay(50);
        Assert.False(publish.IsCompleted);

        releaseHandler.TrySetResult(true);
        await publish.WaitAsync(TimeSpan.FromSeconds(1));

        cancellation.Cancel();
        await subscription.WaitAsync(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task RouteJobRecoveryBackgroundService_RetriesAsAHostedLifecycle()
    {
        var recovered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new RouteJobRecoveryBackgroundService(
            new NoOpRouteJobService(() =>
            {
                recovered.TrySetResult(true);
                return Task.CompletedTask;
            }),
            Options.Create(new RoutingOptions
            {
                RouteJobRecoveryInitialDelaySeconds = 0,
                RouteJobRecoveryIntervalSeconds = 5
            }),
            NullLogger<RouteJobRecoveryBackgroundService>.Instance);

        await service.StartAsync(CancellationToken.None);
        await recovered.Task.WaitAsync(TimeSpan.FromSeconds(1));

        using var stopTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        await service.StopAsync(stopTimeout.Token);
    }

    private sealed class NoOpRouteJobService : IRouteJobService
    {
        private readonly Func<Task> _recover;

        public NoOpRouteJobService(Func<Task>? recover = null) =>
            _recover = recover ?? (() => Task.CompletedTask);

        public Task<string> SubmitAsync(RouteRequest request, List<HazardReport>? hazards = null, CancellationToken cancellationToken = default) =>
            Task.FromResult("noop");

        public Task<string> SubmitOptionsAsync(RouteRequest request, List<HazardReport>? hazards = null, CancellationToken cancellationToken = default) =>
            Task.FromResult("noop");

        public Task ProcessQueuedJobAsync(RouteJobRequestedEvent @event, CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task<RouteJobResult?> GetResultAsync(string jobId, CancellationToken cancellationToken = default) =>
            Task.FromResult<RouteJobResult?>(null);

        public Task RecoverPendingJobsAsync(CancellationToken cancellationToken = default) => _recover();
    }
}
