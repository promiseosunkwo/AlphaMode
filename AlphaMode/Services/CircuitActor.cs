using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Server.Circuits;

namespace AlphaMode.Services;

// Keep the current circuit identity available to short-lived component service scopes.
internal sealed class CircuitActor(AuthenticationStateProvider authentication) : CircuitHandler
{
    private static readonly AsyncLocal<AuthenticationStateProvider?> Active = new();

    internal static AuthenticationStateProvider? Current => Active.Value;

    public override Func<CircuitInboundActivityContext, Task> CreateInboundActivityHandler(
        Func<CircuitInboundActivityContext, Task> next) => async context =>
    {
        var previous = Active.Value;
        Active.Value = authentication;
        try
        {
            await next(context);
        }
        finally
        {
            Active.Value = previous;
        }
    };
}