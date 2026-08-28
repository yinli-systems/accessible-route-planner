using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using AccessCity.API.Models.Identity;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;

namespace AccessCity.API.Services.Security;

public sealed class AdminOnlyRequirement : IAuthorizationRequirement
{
}

/// <summary>
/// Resolves the current user's role from Identity rather than trusting a client-supplied header
/// or an unmaintained role claim in a long-lived JWT. Admin endpoints are intentionally rare, so
/// the extra role lookup is a safer trade-off than widening every access token.
/// </summary>
public sealed class AdminOnlyAuthorizationHandler : AuthorizationHandler<AdminOnlyRequirement>
{
    private const string AdminRole = "Admin";
    private readonly UserManager<AccessCityUser> _userManager;

    public AdminOnlyAuthorizationHandler(UserManager<AccessCityUser> userManager)
    {
        _userManager = userManager;
    }

    protected override async Task HandleRequirementAsync(
        AuthorizationHandlerContext context,
        AdminOnlyRequirement requirement)
    {
        var userId = context.User.FindFirstValue(ClaimTypes.NameIdentifier)
            ?? context.User.FindFirstValue(JwtRegisteredClaimNames.NameId);

        if (string.IsNullOrWhiteSpace(userId))
        {
            return;
        }

        var user = await _userManager.FindByIdAsync(userId);
        if (user is not null && await _userManager.IsInRoleAsync(user, AdminRole))
        {
            context.Succeed(requirement);
        }
    }
}
