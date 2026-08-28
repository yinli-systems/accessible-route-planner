using System.ComponentModel.DataAnnotations;

namespace AccessCity.API.Models.Identity
{
    public record LoginRequest(
        [Required, EmailAddress] string Email,
        [Required] string Password
    );

    public record RegisterRequest(
        [Required, EmailAddress] string Email,
        [Required, MinLength(8)] string Password,
        [Required] string FullName
    );

    public record AuthResponse(
        string Token,
        string RefreshToken,
        string Email,
        string FullName
    );

    public record AuthSessionResponse(
        string Email,
        string FullName
    );

    // Web sessions read the refresh token from an HttpOnly cookie and may send
    // an empty JSON body. Keep native validation in the controller so MVC does
    // not reject cookie-session requests before the action can inspect it.
    public record RefreshTokenRequest(string? Token);

    public record ForgotPasswordRequest(
        [Required, EmailAddress] string Email
    );

    public record ResetPasswordRequest(
        [Required, EmailAddress] string Email,
        [Required] string Token,
        [Required, MinLength(8)] string NewPassword
    );

    public record OAuthProviderResponse(
        string Provider,
        string DisplayName,
        bool Configured
    );

    public record OAuthAuthorizeResponse(
        string Provider,
        string AuthorizationUrl
    );

    public record OAuthCodeExchangeRequest(
        [Required] string Code,
        [Required] string RedirectUri
    );
}
