using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task ExpiryBatchesRespectGraceAndReleasePendingLeagueClaimsOnlyOnce() => WithDatabaseAsync(async (db, options) =>
    {
        var data = await SeedAdmissionAsync(db);
        var ordinary = PaidCup(data.Game, "expiry-ordinary");
        var grace = PaidCup(data.Game, "expiry-grace");
        db.AddRange(ordinary, grace);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [ordinary.Id, grace.Id, data.Paid.TournamentId]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var issued = await Checkout(db, data.Players[0].UserId, clock).IssueAsync(ordinary.Id);
        Assert.True(issued.Succeeded, issued.Error);
        var submitted = await SubmitVerificationFixtureAsync(db, data.Players[1], grace.Id, clock);
        var admission = await CreateAdmission(db, TestActor.Admin).AdmitAsync(data.Paid.TournamentId, [data.Players[2].Id], "Paid pending admission");
        Assert.True(admission.Succeeded, admission.Error);

        var later = new CheckoutClock(clock.Now.AddHours(25));
        await using var left = new ApplicationDbContext(options);
        await using var right = new ApplicationDbContext(options);
        var lateSubmission = Checkout(db, data.Players[0].UserId, later)
            .SubmitAsync(issued.Value, new("Late payer", "Sender bank", later.Now.AddMinutes(-1)));
        var work = Task.WhenAll(Expiry(left, later).RunAsync(1), Expiry(right, later).RunAsync(1));
        await Task.WhenAll(lateSubmission, work);
        Assert.False(lateSubmission.Result.Succeeded);
        Assert.All(work.Result, x => Assert.InRange(x.Processed, 0, 1));
        await Expiry(db, later).RunAsync(100);
        Assert.Equal(0, (await Expiry(db, later).RunAsync(100)).Processed);
        Assert.Equal(ManualTransferStatus.Expired, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == issued.Value)).Status);
        Assert.Equal(ManualTransferStatus.Submitted, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == submitted)).Status);
        Assert.Equal(LeagueMembershipState.Ended, (await db.LeagueMemberships.AsNoTracking().SingleAsync()).State);
        Assert.NotNull((await db.LeagueSeatReservations.AsNoTracking().SingleAsync()).ReleasedAtUtc);
        Assert.Equal(2, await db.LeagueNotificationOutbox.CountAsync(x => x.NotificationKind == "ManualPaymentExpired"));

        later.Now = clock.Now.AddHours(49);
        var credit = Settlement(clock, "LATE-EXPIRY-CREDIT");
        await using var verifier = new ApplicationDbContext(options);
        var competing = Verification(verifier, TestActor.Admin, later).DecideAsync(submitted, ManualPaymentDecisionKind.Approve,
            "Independent late settlement", credit);
        await Task.WhenAll(Expiry(db, later).RunAsync(10), competing);
        Assert.True(competing.Result.Succeeded, competing.Result.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, competing.Result.Value!.Fulfilment);
        Assert.Equal(0, (await Expiry(db, later).RunAsync(10)).Processed);
        Assert.Equal(3, await db.LeagueNotificationOutbox.CountAsync(x => x.NotificationKind == "ManualPaymentExpired"));
        Assert.Equal(3, await db.AuditLogs.CountAsync(x => x.Action == "ManualPaymentExpired"));
        Assert.Single(await db.BankReceiptClaims.ToListAsync());
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
    });

    private static ManualPaymentExpiryBatch Expiry(ApplicationDbContext db, TimeProvider clock) =>
        new(db, new SqlServerTournamentRegistrationLock(db), new SqlServerLeagueTransaction(db), clock);
}
