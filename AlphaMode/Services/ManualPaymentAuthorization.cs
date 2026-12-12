using AlphaMode.Application.Payments;
using AlphaMode.Application.Tournaments.Services;

namespace AlphaMode.Services;

public sealed class ManualPaymentAuthorization(IQualificationAdministrator actor) : IManualPaymentAuthorization
{
    public async Task<string?> GetAuthorizedActorIdAsync(ManualPaymentPermission permission)
    {
        if (!Enum.IsDefined(permission)) return null;
        var adminId = await actor.GetAdministratorIdAsync();
        return string.IsNullOrWhiteSpace(adminId) ? null : adminId;
    }
}
