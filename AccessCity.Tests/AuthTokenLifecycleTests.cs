using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using AccessCity.API.Models.Identity;
using AccessCity.API.Security;

namespace AccessCity.Tests;

public sealed class AuthTokenLifecycleTests : IClassFixture<AccessCityApiFactory>
{
    private readonly AccessCityApiFactory _factory;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public AuthTokenLifecycleTests(AccessCityApiFactory factory) => _factory = factory;

    [Fact]
    public async Task RefreshToken_with_valid_token_returns_new_pair()
    {
        var client = _factory.CreateClient();
        var email = $"rt-{Guid.NewGuid():N}@example.com";
        var reg = await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new RegisterRequest(email, "P@ssword123!", "RT User"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);

        var first = await reg.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(first?.RefreshToken);

        var refresh = await client.PostAsJsonAsync(
            "/api/v1/auth/refresh-token",
            new RefreshTokenRequest(first.RefreshToken));
        refresh.EnsureSuccessStatusCode();
        var second = await refresh.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(second?.Token);
        Assert.NotEqual(first.Token, second.Token);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);
    }

    [Fact]
    public async Task RevokeToken_twice_second_call_returns_400()
    {
        var client = _factory.CreateClient();
        var email = $"rv-{Guid.NewGuid():N}@example.com";
        var reg = await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new RegisterRequest(email, "P@ssword123!", "RV User"),
            JsonOptions);
        Assert.Equal(HttpStatusCode.OK, reg.StatusCode);

        var auth = await reg.Content.ReadFromJsonAsync<AuthResponse>(JsonOptions);
        Assert.NotNull(auth?.RefreshToken);
        var token = auth.RefreshToken;

        var first = await client.PostAsJsonAsync(
            "/api/v1/auth/revoke-token",
            new RefreshTokenRequest(token));
        first.EnsureSuccessStatusCode();

        var second = await client.PostAsJsonAsync(
            "/api/v1/auth/revoke-token",
            new RefreshTokenRequest(token));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
    }

    [Fact]
    public async Task WebSession_Uses_HttpOnly_Cookies_And_Csrf_Header()
    {
        var client = _factory.CreateWebClient();
        client.DefaultRequestHeaders.Add(WebSessionCookies.ClientHeader, WebSessionCookies.WebClient);
        var email = $"web-{Guid.NewGuid():N}@example.com";

        var register = await client.PostAsJsonAsync(
            "/api/v1/auth/register",
            new RegisterRequest(email, "P@ssword123!", "Web User"),
            JsonOptions);
        register.EnsureSuccessStatusCode();
        var body = await register.Content.ReadAsStringAsync();
        Assert.DoesNotContain("\"token\"", body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            register.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith($"{WebSessionCookies.AccessToken}=", StringComparison.Ordinal));
        Assert.Contains(
            register.Headers.GetValues("Set-Cookie"),
            value => value.Contains("HttpOnly", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            register.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith($"{WebSessionCookies.AccessToken}=", StringComparison.Ordinal)
                && value.Contains("SameSite=Lax", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(
            register.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith($"{WebSessionCookies.CsrfToken}=", StringComparison.Ordinal));

        var session = await client.GetAsync("/api/v1/auth/session");
        session.EnsureSuccessStatusCode();
        var sessionBody = await session.Content.ReadFromJsonAsync<AuthSessionResponse>(JsonOptions);
        Assert.Equal(email, sessionBody?.Email);

        var withoutCsrf = await client.PostAsync("/api/v1/auth/revoke-token", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, withoutCsrf.StatusCode);

        // The CSRF boundary must not depend on the client-controlled web
        // marker. A cross-site form cannot set that header, but it can still
        // cause the browser to send the session cookie.
        client.DefaultRequestHeaders.Remove(WebSessionCookies.ClientHeader);
        var withoutClientMarker = await client.PostAsync("/api/v1/auth/revoke-token", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.BadRequest, withoutClientMarker.StatusCode);
        client.DefaultRequestHeaders.Add(WebSessionCookies.ClientHeader, WebSessionCookies.WebClient);

        var csrfCookie = register.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith($"{WebSessionCookies.CsrfToken}=", StringComparison.Ordinal));
        var csrfToken = csrfCookie
            .Split(';', 2)[0]
            .Split('=', 2)[1];
        client.DefaultRequestHeaders.Add(WebSessionCookies.CsrfHeader, csrfToken);

        var refresh = await client.PostAsync("/api/v1/auth/refresh-token", JsonContent.Create(new { }));
        var refreshBody = await refresh.Content.ReadAsStringAsync();
        Assert.True(
            refresh.StatusCode == HttpStatusCode.OK,
            $"Refresh failed with {(int)refresh.StatusCode} {refresh.StatusCode}: {refreshBody}");
        Assert.DoesNotContain("\"token\"", refreshBody, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(
            refresh.Headers.GetValues("Set-Cookie"),
            value => value.StartsWith($"{WebSessionCookies.AccessToken}=", StringComparison.Ordinal));

        var rotatedCsrfCookie = refresh.Headers.GetValues("Set-Cookie")
            .Single(value => value.StartsWith($"{WebSessionCookies.CsrfToken}=", StringComparison.Ordinal));
        var rotatedCsrfToken = rotatedCsrfCookie
            .Split(';', 2)[0]
            .Split('=', 2)[1];
        client.DefaultRequestHeaders.Remove(WebSessionCookies.CsrfHeader);
        client.DefaultRequestHeaders.Add(WebSessionCookies.CsrfHeader, rotatedCsrfToken);

        var withCsrf = await client.PostAsync("/api/v1/auth/revoke-token", JsonContent.Create(new { }));
        Assert.Equal(HttpStatusCode.OK, withCsrf.StatusCode);
    }
}
