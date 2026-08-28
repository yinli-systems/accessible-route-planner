using AccessCity.API.Middleware;
using AccessCity.API.Security;
using Microsoft.AspNetCore.Http;

namespace AccessCity.Tests;

public sealed class WebCookieCsrfMiddlewareTests
{
    [Fact]
    public async Task CookieMutation_without_client_marker_is_rejected()
    {
        var nextCalled = false;
        var context = CreateContext(
            cookies: $"{WebSessionCookies.AccessToken}=access-token; {WebSessionCookies.CsrfToken}=csrf-token");
        var middleware = new WebCookieCsrfMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.Equal(StatusCodes.Status400BadRequest, context.Response.StatusCode);
        Assert.False(nextCalled);
    }

    [Fact]
    public async Task CookieMutation_with_matching_double_submit_token_is_allowed()
    {
        var nextCalled = false;
        var context = CreateContext(
            cookies: $"{WebSessionCookies.AccessToken}=access-token; {WebSessionCookies.CsrfToken}=csrf-token",
            csrfHeader: "csrf-token");
        var middleware = new WebCookieCsrfMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.NotEqual(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    [Fact]
    public async Task Bearer_mutation_without_session_cookie_is_not_subject_to_cookie_csrf_guard()
    {
        var nextCalled = false;
        var context = CreateContext();
        var middleware = new WebCookieCsrfMiddleware(_ =>
        {
            nextCalled = true;
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(context);

        Assert.True(nextCalled);
        Assert.NotEqual(StatusCodes.Status400BadRequest, context.Response.StatusCode);
    }

    private static DefaultHttpContext CreateContext(string? cookies = null, string? csrfHeader = null)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = HttpMethods.Post;
        context.Request.Path = "/api/v1/auth/revoke-token";
        if (!string.IsNullOrWhiteSpace(cookies))
        {
            context.Request.Headers.Cookie = cookies;
        }

        if (!string.IsNullOrWhiteSpace(csrfHeader))
        {
            context.Request.Headers[WebSessionCookies.CsrfHeader] = csrfHeader;
        }

        return context;
    }
}
