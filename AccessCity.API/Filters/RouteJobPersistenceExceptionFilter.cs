using System.Net;
using AccessCity.API.Common;
using AccessCity.API.Exceptions;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace AccessCity.API.Filters;

/// <summary>Maps durable route-job store outages to a retryable 503 response.</summary>
public sealed class RouteJobPersistenceExceptionFilter : IExceptionFilter
{
    private readonly ILogger<RouteJobPersistenceExceptionFilter> _logger;

    public RouteJobPersistenceExceptionFilter(ILogger<RouteJobPersistenceExceptionFilter> logger)
    {
        _logger = logger;
    }

    public void OnException(ExceptionContext context)
    {
        if (context.Exception is not RouteJobPersistenceException exception)
        {
            return;
        }

        _logger.LogWarning(
            exception,
            "Route job store unavailable; returning 503. CorrelationId: {CorrelationId}",
            context.HttpContext.TraceIdentifier);

        context.Result = new ObjectResult(new ApiError(
            "Route job service temporarily unavailable.",
            CorrelationId: context.HttpContext.TraceIdentifier,
            Detail: "Retry the request with backoff."))
        {
            StatusCode = (int)HttpStatusCode.ServiceUnavailable
        };
        context.ExceptionHandled = true;
    }
}
