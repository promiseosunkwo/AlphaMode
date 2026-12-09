using System.Security.Claims;
using AlphaMode.Application.Tournaments.Services;
using Microsoft.AspNetCore.Components.Authorization;

namespace AlphaMode.Services;

public sealed class QualificationAdministrator(AuthenticationStateProvider authentication) : IQualificationAdministrator
{
    public async Task<string?> GetAdministratorIdAsync()
    {
        var user = (await authentication.GetAuthenticationStateAsync()).User;
        return user.Identity?.IsAuthenticated == true && user.IsInRole("Admin")
            ? user.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
    }
}
