using AccessCity.API.Configuration;
using AccessCity.API.Exceptions;
using AccessCity.API.Messaging;
using AccessCity.API.Models;
using AccessCity.API.Services;
using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using NetTopologySuite.Geometries;

namespace AccessCity.Tests;

public sealed class RouteJobShutdownTests
{
    [Fact]
    public async Task SubmitAsync_FailsClosedWhenDurableJobStateCannotBeWritten()
    {
        using var rootProvider = new ServiceCollection().BuildServiceProvider();
        var messageBus = new Mock<IMessageBus>(MockBehavior.Strict);
        var coalescing = new Mock<IRouteCoalescingService>(MockBehavior.Strict);
        var limiter = new Mock<IRouteComputationLimiter>(MockBehavior.Strict);
        var service = new RouteJobService(
            rootProvider.GetRequiredService<IServiceScopeFactory>(),
            messageBus.Object,
            coalescing.Object,
            limiter.Object,
            new ThrowingDistributedCache(),
            new Mock<IHostApplicationLifetime>().Object,
            new ConfigurationBuilder().Build(),
            Options.Create(new RoutingOptions()),
            NullLogger<RouteJobService>.Instance,
            rootProvider);

        var request = CreateRequest();

        await Assert.ThrowsAsync<RouteJobPersistenceException>(() => service.SubmitAsync(request));
        messageBus.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task DispatchSubmission_LeavesJobPendingWhenWorkerPublishFails()
    {
        using var rootProvider = new ServiceCollection().BuildServiceProvider();
        var messageBus = new Mock<IMessageBus>(MockBehavior.Strict);
        messageBus
            .Setup(bus => bus.PublishAsync(
                It.IsAny<RouteJobRequestedEvent>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("broker unavailable"));

        var distributedCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));
        var service = new RouteJobService(
            rootProvider.GetRequiredService<IServiceScopeFactory>(),
            messageBus.Object,
            new Mock<IRouteCoalescingService>(MockBehavior.Strict).Object,
            new Mock<IRouteComputationLimiter>(MockBehavior.Strict).Object,
            distributedCache,
            new Mock<IHostApplicationLifetime>().Object,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Routing:DispatchJobsToWorker"] = "true"
                })
                .Build(),
            Options.Create(new RoutingOptions { DispatchJobsToWorker = true }),
            NullLogger<RouteJobService>.Instance,
            rootProvider);

        var jobId = await service.SubmitAsync(CreateRequest());
        var workItem = await service.DequeueDispatchAsync(CancellationToken.None);

        await service.DispatchSubmissionAsync(workItem, CancellationToken.None);

        var result = await service.GetResultAsync(jobId);
        Assert.NotNull(result);
        Assert.Equal(RouteJobStatus.Pending, result!.Status);
        Assert.Null(result.Error);
        messageBus.Verify(
            bus => bus.PublishAsync(
                It.Is<RouteJobRequestedEvent>(eventArgs => eventArgs.JobId == jobId),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    [Fact]
    public async Task ProcessQueuedJobAsync_PreservesPendingJobWhenHostCancellationInterruptsComputation()
    {
        using var cancellation = new CancellationTokenSource();
        using var rootProvider = new ServiceCollection().BuildServiceProvider();
        var distributedCache = new MemoryDistributedCache(Options.Create(new MemoryDistributedCacheOptions()));

        var coalescing = new Mock<IRouteCoalescingService>(MockBehavior.Strict);
        coalescing
            .Setup(service => service.GetOrComputeAsync(
                It.IsAny<RouteRequest>(),
                It.IsAny<Func<Task<RouteResponse?>>>()))
            .Returns((RouteRequest _, Func<Task<RouteResponse?>> factory) => factory());

        var limiter = new Mock<IRouteComputationLimiter>(MockBehavior.Strict);
        limiter
            .Setup(service => service.TryAcquireAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()))
            .Returns((TimeSpan _, CancellationToken token) =>
            {
                cancellation.Cancel();
                return new ValueTask<RouteComputationLease?>(
                    Task.FromException<RouteComputationLease?>(new OperationCanceledException(token)));
            });

        var service = new RouteJobService(
            rootProvider.GetRequiredService<IServiceScopeFactory>(),
            new Mock<IMessageBus>(MockBehavior.Strict).Object,
            coalescing.Object,
            limiter.Object,
            distributedCache,
            new Mock<IHostApplicationLifetime>().Object,
            new ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Routing:JobComputationQueueTimeoutSeconds"] = "2"
                })
                .Build(),
            Options.Create(new RoutingOptions()),
            NullLogger<RouteJobService>.Instance,
            rootProvider);

        var request = CreateRequest();

        await service.ProcessQueuedJobAsync(
            new RouteJobRequestedEvent("shutdown-pending", request, DateTime.UtcNow),
            cancellation.Token);

        var result = await service.GetResultAsync("shutdown-pending");
        Assert.NotNull(result);
        Assert.Equal(RouteJobStatus.Pending, result!.Status);
        Assert.Null(result.Error);
        Assert.Null(result.CompletedAt);
        Assert.NotNull(result.Request);
        Assert.Equal(request.Start, result.Request!.Start);
        Assert.Equal(request.End, result.Request.End);
        limiter.Verify(
            service => service.TryAcquireAsync(It.IsAny<TimeSpan>(), It.IsAny<CancellationToken>()),
            Times.Once);
    }

    private static RouteRequest CreateRequest() => new()
    {
        Start = new Coordinate(-1.8904, 52.4862),
        End = new Coordinate(-1.8894, 52.4862),
        Profile = "standard"
    };

    private sealed class ThrowingDistributedCache : IDistributedCache
    {
        public byte[]? Get(string key) => throw new InvalidOperationException("cache unavailable");

        public Task<byte[]?> GetAsync(string key, CancellationToken token = default) =>
            Task.FromException<byte[]?>(new InvalidOperationException("cache unavailable"));

        public void Refresh(string key) => throw new InvalidOperationException("cache unavailable");

        public Task RefreshAsync(string key, CancellationToken token = default) =>
            Task.FromException(new InvalidOperationException("cache unavailable"));

        public void Remove(string key) => throw new InvalidOperationException("cache unavailable");

        public Task RemoveAsync(string key, CancellationToken token = default) =>
            Task.FromException(new InvalidOperationException("cache unavailable"));

        public void Set(string key, byte[] value, DistributedCacheEntryOptions options) =>
            throw new InvalidOperationException("cache unavailable");

        public Task SetAsync(
            string key,
            byte[] value,
            DistributedCacheEntryOptions options,
            CancellationToken token = default) =>
            Task.FromException(new InvalidOperationException("cache unavailable"));
    }
}
