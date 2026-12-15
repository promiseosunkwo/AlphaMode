using AlphaMode.Application.Payments;
using AlphaMode.Application.Tournaments.Services;

namespace AlphaMode.Services;

public sealed class ManualPaymentAuthorization(IQualificationAdministrator actor, IAdministrativeGrantReader? grants = null) : IManualPaymentAuthorization
{
    internal static bool UsesAdminRole(ManualPaymentPermission permission) => permission is
        ManualPaymentPermission.VerifyTransfers or ManualPaymentPermission.ApprovePaidLeagueTransfers or
        ManualPaymentPermission.ReconcileReceipts;

    public async Task<string?> GetAuthorizedActorIdAsync(ManualPaymentPermission permission)
    {
        if (!Enum.IsDefined(permission)) return null;
        var adminId = await actor.GetAdministratorIdAsync();
        if (string.IsNullOrWhiteSpace(adminId)) return null;
        return UsesAdminRole(permission) || (grants is not null &&
            await grants.HasGrantAsync(adminId, DatabaseAdministrativeGrantReader.Financial(permission))) ? adminId : null;
    }
}
