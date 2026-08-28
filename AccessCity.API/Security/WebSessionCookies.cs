namespace AccessCity.API.Security;

/// <summary>
/// Browser-session cookie names are centralized so the API, CSRF guard, and
/// web client cannot silently drift apart.
/// </summary>
public static class WebSessionCookies
{
    public const string AccessToken = "accesscity_access";
    public const string RefreshToken = "accesscity_refresh";
    public const string CsrfToken = "accesscity_csrf";
    public const string ClientHeader = "X-AccessCity-Client";
    public const string WebClient = "web";
    public const string CsrfHeader = "X-CSRF-TOKEN";
}
