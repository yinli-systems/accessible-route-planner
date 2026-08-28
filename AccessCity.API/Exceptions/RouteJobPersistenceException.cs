namespace AccessCity.API.Exceptions;

/// <summary>
/// Indicates that the durable route-job envelope could not be written. The
/// HTTP layer maps this to 503 so clients retry instead of treating a transient
/// Redis outage as an application bug.
/// </summary>
public sealed class RouteJobPersistenceException : Exception
{
    public RouteJobPersistenceException(Exception innerException)
        : base("The route job store is temporarily unavailable.", innerException)
    {
    }
}
