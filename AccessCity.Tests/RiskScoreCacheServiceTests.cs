using AccessCity.API.Models;
using AccessCity.API.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace AccessCity.Tests;

public class RiskScoreCacheServiceTests
{
    [Fact]
    public void BuildKey_BucketsNearbyCoordinatesAndRadius()
    {
        using var provider = CreateProvider();
        var cache = provider.GetRequiredService<IRiskScoreCacheService>();

        var keyA = cache.BuildKey(52.48621, -1.89041, 501);
        var keyB = cache.BuildKey(52.48624, -1.89044, 549);

        Assert.Equal(keyA, keyB);
    }

    [Fact]
    public void BuildKey_Includes_Hazard_Fingerprint_And_Profile()
    {
        using var provider = CreateProvider();
        var cache = provider.GetRequiredService<IRiskScoreCacheService>();
        var hazard = new HazardReport
        {
            Id = Guid.Parse("aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee"),
            Location = new NetTopologySuite.Geometries.Point(-1.8904, 52.4862) { SRID = 4326 },
            Type = "pothole",
            Status = HazardStatus.Reported,
            ReportedAt = new DateTime(2026, 8, 1, 0, 0, 0, DateTimeKind.Utc)
        };

        var withHazard = cache.BuildKey("risk-score", 52.4862, -1.8904, 500, new[] { hazard }, "standard");
        var withSameHazardWheelchair = cache.BuildKey("risk-score", 52.4862, -1.8904, 500, new[] { hazard }, "manual-wheelchair");
        var withoutHazard = cache.BuildKey("risk-score", 52.4862, -1.8904, 500, Array.Empty<HazardReport>(), "standard");
        var routeAligned = RouteRequestFingerprint.RiskScoreContext(new[] { hazard }, "standard");

        Assert.Contains(routeAligned, withHazard, StringComparison.Ordinal);
        Assert.NotEqual(withHazard, withSameHazardWheelchair);
        Assert.NotEqual(withHazard, withoutHazard);
        Assert.Contains(RouteRequestFingerprint.AlgorithmVersion, withHazard, StringComparison.Ordinal);
    }

    [Fact]
    public async Task GetOrComputeAsync_ReusesCachedRiskScore()
    {
        using var provider = CreateProvider();
        var cache = provider.GetRequiredService<IRiskScoreCacheService>();
        var calls = 0;

        var first = await cache.GetOrComputeAsync(
            "risk-score:test",
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new RiskScoreResponse { OverallRisk = 0.42 });
            });

        var second = await cache.GetOrComputeAsync(
            "risk-score:test",
            _ =>
            {
                Interlocked.Increment(ref calls);
                return Task.FromResult(new RiskScoreResponse { OverallRisk = 0.99 });
            });

        Assert.Equal(0.42, first.OverallRisk);
        Assert.Equal(0.42, second.OverallRisk);
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task GetOrComputeAsync_CallerCancellationStopsWaitingButDoesNotCancelSharedFill()
    {
        using var provider = CreateProvider();
        var cache = provider.GetRequiredService<IRiskScoreCacheService>();
        var factoryEntered = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFactory = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        using var canceled = new CancellationTokenSource();
        await canceled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cache.GetOrComputeAsync(
            "risk-score:caller-canceled",
            async token =>
            {
                Interlocked.Increment(ref calls);
                factoryEntered.SetResult(true);
                await releaseFactory.Task.WaitAsync(token);
                return new RiskScoreResponse { OverallRisk = 0.37 };
            },
            canceled.Token));

        await factoryEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        releaseFactory.SetResult(true);

        var result = await cache.GetOrComputeAsync(
            "risk-score:caller-canceled",
            _ => Task.FromResult(new RiskScoreResponse { OverallRisk = 0.99 }));

        Assert.Equal(1, calls);
        Assert.Equal(0.37, result.OverallRisk);
    }

    private static ServiceProvider CreateProvider()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["RiskScoring:CacheTtlSeconds"] = "30",
                ["RiskScoring:CacheFillTimeoutSeconds"] = "5",
                ["RiskScoring:CacheCoordinatePrecision"] = "4",
                ["RiskScoring:CacheRadiusBucketMetres"] = "50"
            })
            .Build();

        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddDistributedMemoryCache();
#pragma warning disable EXTEXP0018
        services.AddHybridCache();
#pragma warning restore EXTEXP0018
        services.AddScoped<IRiskScoreCacheService, RiskScoreCacheService>();
        return services.BuildServiceProvider();
    }
}
