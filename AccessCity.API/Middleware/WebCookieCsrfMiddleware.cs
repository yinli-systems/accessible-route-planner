using System.Security.Cryptography;
using System.Text;
using AccessCity.API.Common;
using AccessCity.API.Security;

namespace AccessCity.API.Middleware;

/// <summary>
/// Protects browser cookie sessions from cross-site state-changing requests.
/// Native clients continue using the bearer-token path and are not subject to
/// this browser-only double-submit check.
/// </summary>
public sealed class WebCookieCsrfMiddleware
{
    private static readonly HashSet<string> SafeMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        HttpMethods.Get,
        HttpMethods.Head,
        HttpMethods.Options,
        HttpMethods.Trace
    };

    private readonly RequestDelegate _next;

    public WebCookieCsrfMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!IsProtectedBrowserMutation(context))
        {
            await _next(context);
            return;
        }

        var cookieToken = context.Request.Cookies[WebSessionCookies.CsrfToken];
        var headerToken = context.Request.Headers[WebSessionCookies.CsrfHeader].ToString();
        if (string.IsNullOrWhiteSpace(cookieToken)
            || string.IsNullOrWhiteSpace(headerToken)
            || !CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(cookieToken),
                Encoding.UTF8.GetBytes(headerToken)))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(
                new ApiError(
                    "CSRF validation failed.",
                    CorrelationId: context.TraceIdentifier,
                    Detail: "Refresh the browser session and retry the request."),
                context.RequestAborted);
            return;
        }

        await _next(context);
    }

    private static bool IsProtectedBrowserMutation(HttpContext context)
    {
        // Do not use a client-controlled marker header as the security
        // boundary. A cross-site HTML form cannot set X-AccessCity-Client,
        // so gating CSRF on that header would let cookie-authenticated form
        // posts bypass the protection. Native bearer requests normally carry
        // no session cookies and therefore remain outside this guard.
        if (SafeMethods.Contains(context.Request.Method)
            || !context.Request.Path.StartsWithSegments("/api/v1"))
        {
            return false;
        }

        var hasSessionCookie = context.Request.Cookies.ContainsKey(WebSessionCookies.AccessToken)
            || context.Request.Cookies.ContainsKey(WebSessionCookies.RefreshToken);
        if (!hasSessionCookie)
        {
            return false;
        }

        var path = context.Request.Path.Value ?? string.Empty;
        return !path.Equals("/api/v1/auth/login", StringComparison.OrdinalIgnoreCase)
            && !path.Equals("/api/v1/auth/register", StringComparison.OrdinalIgnoreCase);
    }
}
