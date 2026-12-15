using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tests.Tournaments;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task CheckoutSnapshotsBankDetailsAndOnlyRecordsOwnerEvidence() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cup = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        cup.Slug = "manual-checkout-cup";
        cup.EntryFee = 250;
        cup.StartDate = DateTime.UtcNow.AddDays(5);
        cup.EndDate = cup.StartDate.AddDays(1);
        var disabledCup = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        disabledCup.Slug = "manual-disabled-cup";
        disabledCup.EntryFee = 100;
        var expiringCup = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        expiringCup.Slug = "manual-expiring-cup";
        expiringCup.EntryFee = 200;
        db.AddRange(cup, disabledCup, expiringCup);
        await db.SaveChangesAsync();

        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var bank = await ConfigureCheckoutAsync(db, [cup.Id, disabledCup.Id, expiringCup.Id]);
        var owner = Checkout(db, data.Players[0].UserId, clock);
        var issued = await owner.IssueAsync(cup.Id);
        Assert.True(issued.Succeeded, issued.Error);
        var again = await owner.IssueAsync(cup.Id);
        Assert.True(again.Succeeded, again.Error);
        Assert.Equal(issued.Value, again.Value);
        var expiring = await owner.IssueAsync(expiringCup.Id);
        Assert.True(expiring.Succeeded, expiring.Error);
        var snapshot = (await owner.GetAsync(issued.Value)).Value!;
        Assert.Equal(250, snapshot.Amount);
        Assert.Equal("1234567890", snapshot.AccountNumber);
        Assert.Equal("NGN", snapshot.Currency);
        Assert.Matches("^AM-[A-Z2-9]{12}$", snapshot.Reference);
        Assert.Equal(clock.Now.AddHours(24), snapshot.PaymentDeadline);
        Assert.Equal(clock.Now.AddHours(48), snapshot.VerificationDeadline);
        Assert.Equal(snapshot.PaymentDeadline, (await db.TournamentEntryHolds.SingleAsync(x => x.TournamentId == cup.Id)).ExpiresAtUtc);
        Assert.NotEqual(snapshot.Reference, (await owner.GetAsync(expiring.Value)).Value!.Reference);

        var outsider = Checkout(db, data.Players[1].UserId, clock);
        var anonymous = Checkout(db, null, clock);
        var evidence = new ManualTransferEvidence("Sender", "Sender Bank", clock.Now.AddMinutes(-1));
        foreach (var denied in new[] { outsider, anonymous })
        {
            Assert.False((await denied.GetAsync(issued.Value)).Succeeded);
            Assert.False((await denied.SubmitAsync(issued.Value, evidence)).Succeeded);
        }
        Assert.False((await anonymous.IssueAsync(cup.Id)).Succeeded);
        Assert.Empty((await outsider.ListAsync()).Value!.Items);

        Assert.True((await Foundation(db, TestActor.Admin).SetStatusAsync(bank.Id, bank.RevisionId,
            ReceivingBankAccountStatus.Disabled, "Disable test destination")).Succeeded);
        Assert.False((await outsider.IssueAsync(disabledCup.Id)).Succeeded);
        Assert.Equal(snapshot, (await owner.GetAsync(issued.Value)).Value);

        Assert.True((await owner.SubmitAsync(issued.Value, evidence)).Succeeded);
        Assert.True((await owner.SubmitAsync(issued.Value, evidence with { SenderName = " Sender " })).Succeeded);
        Assert.False((await owner.SubmitAsync(issued.Value, evidence with { SenderName = "Other Sender" })).Succeeded);
        Assert.Equal(ManualTransferStatus.Submitted, (await owner.GetAsync(issued.Value)).Value!.Status);
        Assert.Empty((await owner.GetAsync(issued.Value)).Value!.AccountNumber);
        Assert.Equal(snapshot.VerificationDeadline, (await db.TournamentEntryHolds.SingleAsync(x => x.TournamentId == cup.Id)).ExpiresAtUtc);
        Assert.Single(await db.ManualTransferSubmissions.ToListAsync());
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());

        clock.Now = clock.Now.AddHours(25);
        Assert.Equal(ManualTransferStatus.Expired, (await owner.GetAsync(expiring.Value)).Value!.Status);
        Assert.False((await owner.SubmitAsync(expiring.Value, evidence)).Succeeded);
        Assert.False((await owner.IssueAsync(expiringCup.Id)).Succeeded);
        Assert.Equal(2, (await owner.ListAsync()).Value!.TotalCount);

        var free = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        free.Slug = "manual-regression-free";
        db.Entry(free).State = EntityState.Added;
        await db.SaveChangesAsync();
        var freeRegistration = await AdmissionRegistration(db, new TestActor(data.Players[0].UserId))
            .RegisterAsync(new() { TournamentId = free.Id, PlayerId = data.Players[0].Id });
        Assert.True(freeRegistration.Succeeded, freeRegistration.Error);
        Assert.Equal(TournamentRegistrationStatus.Registered, freeRegistration.Value!.Status);
    });

    [LeagueSqlFact]
    public Task LeagueCheckoutValidatesTheExactPendingAdmission() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var second = await db.Tournaments.SingleAsync(t => t.Id == data.Race.TournamentId);
        second.EntryFee = 25;
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [data.Paid.TournamentId, data.Race.TournamentId]);

        var admin = CreateAdmission(db, TestActor.Admin);
        var firstAdmission = await admin.AdmitAsync(data.Paid.TournamentId, [data.Players[0].Id], "Paid selection");
        Assert.True(firstAdmission.Succeeded, firstAdmission.Error);
        var secondAdmission = await admin.AdmitAsync(data.Race.TournamentId, [data.Players[1].Id], "Other paid selection");
        Assert.True(secondAdmission.Succeeded, secondAdmission.Error);
        var seat = await db.LeagueSeatReservations.SingleAsync(r => r.PlayerId == data.Players[0].Id);
        var checkout = Checkout(db, data.Players[0].UserId);
        Assert.False((await Checkout(db, data.Players[2].UserId).IssueAsync(data.Paid.TournamentId, seat.Id)).Succeeded);
        Assert.False((await checkout.IssueAsync(data.Race.TournamentId, seat.Id)).Succeeded);
        var pending = (await checkout.ListAsync()).Value!;
        Assert.Null(Assert.Single(pending.Items).RequestId);
        var issued = await checkout.IssueAsync(data.Paid.TournamentId, seat.Id);
        Assert.True(issued.Succeeded, issued.Error);
        var request = await db.ManualPaymentRequests.SingleAsync();
        Assert.Equal(seat.Id, request.LeagueSeatReservationId);
        Assert.Null(request.TournamentEntryHoldId);
        Assert.True(request.PaymentDeadlineUtc <= seat.ExpiresAtUtc);
        Assert.True(request.VerificationHoldUntilUtc <= seat.ExpiresAtUtc);
        Assert.Equal(issued.Value, Assert.Single((await checkout.ListAsync()).Value!.Items).RequestId);
        Assert.True((await checkout.SubmitAsync(issued.Value, new("Sender", "Bank", DateTimeOffset.UtcNow.AddMinutes(-1)))).Succeeded);
        Assert.Equal(LeagueMembershipState.PendingAdmission,
            (await db.LeagueMemberships.SingleAsync(m => m.PlayerId == data.Players[0].Id)).State);
        Assert.Equal(seat.ExpiresAtUtc, (await db.LeagueSeatReservations.SingleAsync(r => r.Id == seat.Id)).ExpiresAtUtc);
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());

        var otherSeat = await db.LeagueSeatReservations.SingleAsync(r => r.PlayerId == data.Players[1].Id);
        var otherClaim = await db.LeagueMemberships.SingleAsync(m => m.PlayerId == data.Players[1].Id);
        db.Remove(otherClaim);
        await db.SaveChangesAsync();
        var invalid = await Checkout(db, data.Players[1].UserId).IssueAsync(data.Race.TournamentId, otherSeat.Id);
        Assert.False(invalid.Succeeded);
        Assert.Contains("pending admission", invalid.Error);
    });

    [LeagueSqlFact]
    public Task ConcurrentCheckoutCanOnlyHoldTheLastSeatOnce() => WithDatabaseAsync(async (db, options) =>
    {
        var game = TestData.Game("Last Checkout");
        var one = TestData.Player("CheckoutOne");
        var two = TestData.Player("CheckoutTwo");
        var cup = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
        cup.EntryFee = 25;
        cup.MaxPlayers = 1;
        db.AddRange(game, one, two, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);

        await using var first = new ApplicationDbContext(options);
        await using var second = new ApplicationDbContext(options);
        var attempts = await Task.WhenAll(Checkout(first, one.UserId).IssueAsync(cup.Id),
            Checkout(second, two.UserId).IssueAsync(cup.Id));
        Assert.Single(attempts.Where(x => x.Succeeded));
        Assert.Contains("full", Assert.Single(attempts.Where(x => !x.Succeeded)).Error);
        Assert.Single(await db.TournamentEntryHolds.ToListAsync());
        Assert.Single(await db.ManualPaymentRequests.ToListAsync());
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
    });

    [LeagueSqlFact]
    public Task BrowserCheckoutKeepsRegistrationPending() => WithDatabaseAsync(async (db, _) =>
    {
        if (Environment.GetEnvironmentVariable("ALPHAMODE_MANUAL_CHECKOUT_TEST_BROWSER") is not { Length: > 0 } browser)
            return;

        var game = TestData.Game("Browser Checkout");
        var cup = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
        cup.EntryFee = 250;
        db.AddRange(game, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);

        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!, browser,
            prepareCheckoutPlayer: async email =>
            {
                var user = await db.Users.SingleAsync(x => x.Email == email);
                db.Players.Add(new Player { UserId = user.Id, GamerTag = "CheckoutBrowser", IsActive = true });
                await db.SaveChangesAsync();
            });

        Assert.Equal(ManualTransferStatus.Submitted, (await db.ManualPaymentRequests.SingleAsync()).Status);
        Assert.Single(await db.ManualTransferSubmissions.ToListAsync());
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
    });

    [LeagueSqlFact]
    public Task CheckoutRejectsLockedRostersAndExistingFixtures() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cup = TestData.Tournament(data.Game, TournamentStatus.RegistrationOpen);
        cup.Slug = "manual-fixtures-cup";
        cup.EntryFee = 25;
        db.Add(cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id, data.Paid.TournamentId]);

        var actor = data.Players[0].UserId;
        var admission = await CreateAdmission(db, TestActor.Admin)
            .AdmitAsync(data.Paid.TournamentId, [data.Players[0].Id], "Selection before lock");
        Assert.True(admission.Succeeded, admission.Error);
        var tier = await db.LeagueTiers.SingleAsync(x => x.Id == data.Paid.Id);
        tier.ScheduledRosterLockAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.SaveChangesAsync();
        var locked = await Checkout(db, actor).IssueAsync(tier.TournamentId);
        Assert.False(locked.Succeeded);
        Assert.Contains("roster is locked", locked.Error);

        var match = TestData.Match(data.Game, data.Players[1], data.Players[2], cup);
        db.Entry(match).State = EntityState.Added;
        db.Entry(match.Score!).State = EntityState.Added;
        await db.SaveChangesAsync();
        var fixture = await Checkout(db, actor).IssueAsync(cup.Id);
        Assert.False(fixture.Succeeded);
        Assert.Contains("fixtures", fixture.Error);
        Assert.Empty(await db.ManualPaymentRequests.ToListAsync());
    });

    private static ManualCheckoutService Checkout(ApplicationDbContext db, string? user, TimeProvider? clock = null)
    {
        var actor = new TestActor(user);
        return new(db, actor, new SqlServerTournamentRegistrationLock(db), new SqlServerLeagueTransaction(db),
            AdmissionRegistration(db, actor), clock ?? TimeProvider.System, Qualification(db));
    }

    private static async Task<BankAccountSummary> ConfigureCheckoutAsync(ApplicationDbContext db, Guid[] tournaments)
    {
        var service = Foundation(db, TestActor.Admin);
        var details = new BankAccountDetails("Checkout", "Checkout Test Bank", "000101", "Fixture Holder", "NGN");
        Assert.True((await service.AddAccountAsync(new(details, "1234567890"), "Test setup")).Succeeded);
        var account = Assert.Single((await service.GetAccountsAsync()).Value!);
        Assert.True((await service.VerifyAsync(account.Id, account.RevisionId, "1234567890", "000101",
            "Bank statement", null, "Test verification")).Succeeded);
        Assert.True((await service.SetStatusAsync(account.Id, account.RevisionId, ReceivingBankAccountStatus.Active, "Enable")).Succeeded);
        foreach (var tournament in tournaments)
        {
            var saved = await service.SaveTournamentAsync(tournament, new(account.RevisionId, 24, 24, "Use the checkout reference."));
            Assert.True(saved.Succeeded, saved.Error);
        }
        return account;
    }

    private sealed class CheckoutClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
