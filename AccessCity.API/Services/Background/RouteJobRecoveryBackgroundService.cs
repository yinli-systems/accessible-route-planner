namespace AccessCity.API.Services.Background;

using AccessCity.API.Configuration;
using Microsoft.Extensions.Options;

public sealed class RouteJobRecoveryBackgroundService : BackgroundService
{
    private readonly IRouteJobService _routeJobs;
    private readonly RoutingOptions _options;
    private readonly ILogger<RouteJobRecoveryBackgroundService> _logger;

    public RouteJobRecoveryBackgroundService(
        IRouteJobService routeJobs,
        IOptions<RoutingOptions> options,
        ILogger<RouteJobRecoveryBackgroundService> logger)
    {
        _routeJobs = routeJobs;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            // Let Redis, Kafka and the readiness warmup finish connecting before
            // the first scan. Continue scanning because a dependency may be
            // unavailable during startup and become healthy later.
            var initialDelay = Math.Clamp(_options.RouteJobRecoveryInitialDelaySeconds, 0, 300);
            if (initialDelay > 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(initialDelay), stoppingToken);
            }

            var interval = TimeSpan.FromSeconds(
                Math.Clamp(_options.RouteJobRecoveryIntervalSeconds, 5, 300));
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await _routeJobs.RecoverPendingJobsAsync(stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Durable route job recovery pass failed; the next pass will retry.");
                }

                await Task.Delay(interval, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Normal host shutdown.
        }
    }
}
