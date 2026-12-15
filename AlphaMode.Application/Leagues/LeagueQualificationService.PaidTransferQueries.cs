using AlphaMode.Application.Common.Models;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Tournaments.Services;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Leagues;

public sealed record PaidTierTransferView(Guid InvitationId, string Player, string Source, string Destination, DateTimeOffset Deadline,
    bool Requested, Guid? TermsId, int Revision, decimal Credit, decimal Fee, decimal Allocation, decimal TopUp, decimal Refund,
    bool Consented, bool Completed, Guid? TopUpRequest, decimal Refunded, Guid? SourceAccountRevision, Guid? DestinationAccountRevision,
    Guid? OperatingEntity, Guid? ReceiptId, AlphaMode.Domain.Enums.SettlementProvenance? Provenance = null);

public sealed partial class LeagueQualificationService
{
    public async Task<Result<IReadOnlyList<PaidTierTransferView>>> GetPaidTransfersAsync(IQualificationAdministrator identity,
        IManualPaymentAuthorization finance, bool administrator, CancellationToken token = default)
    {
        var actor = administrator
            ? await finance.GetAuthorizedActorIdAsync(ManualPaymentPermission.ApprovePaidLeagueTransfers)
            : await identity.GetUserIdAsync();
        if (actor is null) return Result<IReadOnlyList<PaidTierTransferView>>.Failure("Access denied.");
        var query = from offer in db.TournamentInvitations.AsNoTracking()
                    join seat in db.LeagueSeatReservations on offer.LeagueSeatReservationId equals seat.Id
                    join player in db.Players on seat.PlayerId equals player.Id
                    join membership in db.LeagueMemberships on offer.PaidSourceMembershipId equals membership.Id
                    join sourceTier in db.LeagueTiers on membership.LeagueTierId equals sourceTier.Id
                    join destinationTier in db.LeagueTiers on seat.LeagueTierId equals destinationTier.Id
                    join source in db.Tournaments on sourceTier.TournamentId equals source.Id
                    join destination in db.Tournaments on destinationTier.TournamentId equals destination.Id
                    let request = db.LeagueTransferRequests.FirstOrDefault(x => x.OperationId == offer.Id)
                    let terms = db.PaidLeagueTransferTerms.Where(x => x.InvitationId == offer.Id).OrderByDescending(x => x.Revision).FirstOrDefault()
                    where administrator ? request != null : player.UserId == actor
                    orderby offer.IssuedAtUtc descending, offer.Id
                    select new
                    {
                        offer.Id, player.GamerTag, Source = source.Name, Destination = destination.Name, offer.DeadlineAtUtc,
                        Requested = request != null, Terms = terms,
                        Provenance = db.BankReceiptClaims.Where(x => x.Id == terms!.OriginalReceiptId)
                            .Select(x => (AlphaMode.Domain.Enums.SettlementProvenance?)x.SettlementProvenance).FirstOrDefault(),
                        SourceRevision = administrator ? db.ManualPaymentRequests.Where(x =>
                            x.TournamentRegistrationId == membership.TournamentRegistrationId &&
                            x.FulfilmentStatus == AlphaMode.Domain.Enums.ManualPaymentFulfilmentStatus.Registered)
                            .Select(x => (Guid?)x.ReceivingBankAccountRevisionId).FirstOrDefault() : null,
                        Refunded = db.ManualPaymentReconciliationEvents.Where(x => db.ManualPaymentReconciliationCases.Any(c =>
                            c.Id == x.ReconciliationCaseId && c.PaidLeagueTransferTermsId == terms!.Id)).Sum(x => x.RefundAmount)
                    };
        var data = await query.Take(50).ToListAsync(token);
        return Result<IReadOnlyList<PaidTierTransferView>>.Success(data.Select(x => new PaidTierTransferView(x.Id, x.GamerTag,
            x.Source, x.Destination, x.DeadlineAtUtc, x.Requested, x.Terms?.Id, x.Terms?.Revision ?? 0,
            x.Terms?.OriginalCredit ?? 0m, x.Terms?.DestinationFee ?? 0m, x.Terms?.CreditAllocation ?? 0m,
            x.Terms?.TopUp ?? 0m, x.Terms?.RefundObligation ?? 0m, x.Terms?.ConsentedAtUtc != null, x.Terms?.CommittedAtUtc != null,
            x.Terms?.TopUpRequestId, x.Refunded ?? 0m, x.SourceRevision,
            administrator ? x.Terms?.DestinationAccountRevisionId : null, administrator ? x.Terms?.OperatingEntityId : null,
            administrator ? x.Terms?.OriginalReceiptId : null, x.Provenance)).ToArray());
    }
}
