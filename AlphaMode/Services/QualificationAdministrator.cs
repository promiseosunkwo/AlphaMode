using System.Security.Claims;
using AlphaMode.Application.Tournaments.Services;
using Microsoft.AspNetCore.Components.Authorization;

namespace AlphaMode.Services;

public sealed class QualificationAdministrator(AuthenticationStateProvider authentication, IHttpContextAccessor http)
    : IQualificationAdministrator
{
    public async Task<string?> GetAdministratorIdAsync()
    {
        var user = await GetPrincipalAsync();
        return user?.Identity?.IsAuthenticated == true && user.IsInRole("Admin")
            ? user.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
    }

    public async Task<string?> GetUserIdAsync()
    {
        var user = await GetPrincipalAsync();
        return user?.Identity?.IsAuthenticated == true
            ? user.FindFirstValue(ClaimTypes.NameIdentifier)
            : null;
    }

    private async Task<ClaimsPrincipal?> GetPrincipalAsync()
    {
        if (CircuitActor.Current is { } circuit)
            return (await circuit.GetAuthenticationStateAsync()).User;

        if (http.HttpContext is { } request)
            return request.User;

        try
        {
            return (await authentication.GetAuthenticationStateAsync()).User;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }
}