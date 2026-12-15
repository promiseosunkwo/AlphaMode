using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.EntityFrameworkCore;
using AlphaMode.Application.Tests.Tournaments;
using Registration = AlphaMode.Domain.Entities.TournamentRegistration;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task VerificationCompletesAnOrdinaryAndLeagueEntryAndPreservesHistory() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cup = PaidCup(data.Game, "verification-ordinary", 1);
        db.Add(cup);
        await db.SaveChangesAsync();
        var account = await ConfigureCheckoutAsync(db, [cup.Id, data.Paid.TournamentId]);
        var player = data.Players[0];
        var leaguePlayer = data.Players[1];
        var admission = await CreateAdmission(db, TestActor.Admin).AdmitAsync(data.Paid.TournamentId, [leaguePlayer.Id], "Select player");
        Assert.True(admission.Succeeded, admission.Error);

        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var request = await SubmitVerificationFixtureAsync(db, player, cup.Id, clock);
        var leagueRequest = await SubmitVerificationFixtureAsync(db, leaguePlayer, data.Paid.TournamentId, clock);
        var admin = Verification(db, TestActor.Admin, clock);
        var denied = Verification(db, new TestActor(player.UserId), clock);
        Assert.False((await denied.AccountsAsync()).Succeeded);
        Assert.False((await denied.ListAsync(new(), 1, 10)).Succeeded);
        Assert.False((await denied.GetAsync(request)).Succeeded);
        Assert.False((await denied.DecideAsync(request, ManualPaymentDecisionKind.Reject, "Denied")).Succeeded);

        var rows = await admin.ListAsync(new("verification-ordinary", account.Id, player.GamerTag, null,
            ManualTransferStatus.Submitted, DateOnly.FromDateTime(clock.Now.UtcDateTime), DateOnly.FromDateTime(clock.Now.UtcDateTime)), 1, 10);
        Assert.True(rows.Succeeded, rows.Error);
        var row = Assert.Single(rows.Value!.Items);
        Assert.Equal(request, row.Id);
        Assert.Equal("7890", row.AccountEnding);
        Assert.Equal(request, Assert.Single((await admin.ListAsync(new(Reference: row.Reference), 1, 10)).Value!.Items).Id);

        var credit = Settlement(clock, "bank-ordinary-001");
        Assert.False((await admin.DecideAsync(request, ManualPaymentDecisionKind.Approve, "Unchecked",
            credit with { IndependentlyConfirmed = false })).Succeeded);
        var before = await db.TournamentEntryHolds.SingleAsync(h => h.TournamentId == cup.Id);
        var info = await admin.DecideAsync(request, ManualPaymentDecisionKind.RequestInformation, "Details differ", playerMessage: "Clarify sender.");
        Assert.True(info.Succeeded, info.Error);
        Assert.Equal(ManualTransferStatus.NeedsInformation, info.Value!.Status);
        Assert.Equal("Clarify sender.", (await Checkout(db, player.UserId, clock).GetAsync(request)).Value!.PlayerMessage);
        Assert.Equal(before.ExpiresAtUtc, (await db.TournamentEntryHolds.SingleAsync(h => h.TournamentId == cup.Id)).ExpiresAtUtc);
        clock.Now = clock.Now.AddMinutes(2);
        Assert.True((await Checkout(db, player.UserId, clock).SubmitAsync(request, new("Corrected payer", "Sender Bank",
            clock.Now.AddMinutes(-1)))).Succeeded);
        var ordinary = await admin.DecideAsync(request, ManualPaymentDecisionKind.Approve, "Matched the independent statement", credit);
        Assert.True(ordinary.Succeeded, ordinary.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, ordinary.Value!.Fulfilment);
        Assert.False((await admin.DecideAsync(request, ManualPaymentDecisionKind.Approve, "Duplicate approval", credit)).Succeeded);

        var league = await admin.DecideAsync(leagueRequest, ManualPaymentDecisionKind.Approve, "Matched league credit",
            Settlement(clock, "bank-league-002"));
        Assert.True(league.Succeeded, league.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, league.Value!.Fulfilment);
        var membership = await db.LeagueMemberships.SingleAsync(x => x.PlayerId == leaguePlayer.Id);
        Assert.Equal(LeagueMembershipState.Active, membership.State);
        Assert.NotNull(membership.TournamentRegistrationId);
        Assert.NotNull((await db.LeagueSeatReservations.SingleAsync(x => x.PlayerId == leaguePlayer.Id)).ReleasedAtUtc);
        var detail = (await admin.GetAsync(request)).Value!;
        Assert.Equal(2, detail.Evidence.Count);
        Assert.Equal(2, detail.Decisions.Count);
        Assert.Equal("BANK-ORDINARY-001", detail.Credit!.TransactionId);
        Assert.All(await db.TournamentRegistrations.ToListAsync(), x =>
        {
            Assert.Equal(TournamentRegistrationStatus.Registered, x.Status);
            Assert.Null(x.CheckedInAt);
        });
        Assert.Equal(2, await db.TournamentRegistrations.CountAsync());
        Assert.Equal(2, await db.Payments.CountAsync(p => p.Method == PaymentMethod.BankTransfer && p.Status == PaymentStatus.Completed &&
            p.TournamentRegistrationId != null && p.PaymentProvider == null));
        var audit = await db.AuditLogs.Where(x => x.Action == "ManualPaymentDecision").ToListAsync();
        Assert.Equal(3, audit.Count);
        Assert.All(audit, x => Assert.DoesNotContain("BANK-ORDINARY-001", x.Changes));
        Assert.Equal(3, await db.LeagueNotificationOutbox.CountAsync(x => x.NotificationKind == "ManualPaymentDecision" && x.DeliveredAtUtc != null));
        Assert.Equal(3, await db.Notifications.CountAsync());
        Assert.Equal(50, (await new PaymentService(db, TestActor.Admin).GetSummaryAsync()).Value!.CompletedRevenue);
    });

    [LeagueSqlFact]
    public Task VerificationReconcilesRealCreditsWhenRegistrationCannotBeCompleted() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var game = data.Game;
        var cases = new[] { "amount", "currency", "full", "fixtures", "inactive", "expired", "roster", "mismatched" };
        var cups = cases.Take(6).ToDictionary(x => x, x => PaidCup(game, "reconcile-" + x, 1));
        foreach (var cup in cups.Values) db.Add(cup);
        var race = await db.Tournaments.SingleAsync(t => t.Id == data.Race.TournamentId);
        race.EntryFee = 25;
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, cups.Values.Select(x => x.Id).Concat([data.Paid.TournamentId, race.Id]).ToArray());

        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var actor = data.Players[0];
        var requests = new Dictionary<string, Guid>();
        foreach (var (key, cup) in cups)
            requests.Add(key, await SubmitVerificationFixtureAsync(db, actor, cup.Id, clock));
        var leaguePlayer = data.Players[1];
        var mismatchPlayer = data.Players[2];
        var other = await CreateAdmission(db, TestActor.Admin).AdmitAsync(data.Paid.TournamentId, [leaguePlayer.Id], "Select paid player");
        Assert.True(other.Succeeded, other.Error);
        var mismatch = await CreateAdmission(db, TestActor.Admin).AdmitAsync(race.Id, [mismatchPlayer.Id], "Select other player");
        Assert.True(mismatch.Succeeded, mismatch.Error);
        requests.Add("roster", await SubmitVerificationFixtureAsync(db, leaguePlayer, data.Paid.TournamentId, clock));
        requests.Add("mismatched", await SubmitVerificationFixtureAsync(db, mismatchPlayer, race.Id, clock));

        // Swap the association onto a seat in the wrong tier and owned by another player. The existing FK only checks the seat ID.
        var mismatchedSeat = await db.LeagueSeatReservations.SingleAsync(s => s.PlayerId == leaguePlayer.Id);
        var extra = new LeagueSeatReservation
        {
            LeagueSeasonId = mismatchedSeat.LeagueSeasonId, LeagueTierId = mismatchedSeat.LeagueTierId,
            PlayerId = data.Players[6].Id, AdmissionSource = LeagueAdmissionSource.DirectSelection,
            ReservedAtUtc = clock.Now, ExpiresAtUtc = clock.Now.AddHours(1)
        };
        db.LeagueSeatReservations.Add(extra);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE ManualPaymentRequests SET LeagueSeatReservationId = {extra.Id} WHERE Id = {requests["mismatched"]}");
        var expiredTournament = await db.Tournaments.SingleAsync(x => x.Id == cups["expired"].Id);
        expiredTournament.Status = TournamentStatus.Upcoming;
        var locked = await db.LeagueTiers.SingleAsync(x => x.Id == data.Paid.Id);
        locked.ScheduledRosterLockAtUtc = clock.Now.AddMinutes(-1);
        db.TournamentRegistrations.Add(new Registration { TournamentId = cups["full"].Id,
            PlayerId = data.Players[3].Id, Status = TournamentRegistrationStatus.Registered });
        var fixture = TestData.Match(game, data.Players[3], data.Players[4], cups["fixtures"]);
        db.Entry(fixture).State = EntityState.Added;
        db.Entry(fixture.Score!).State = EntityState.Added;
        await db.SaveChangesAsync();

        foreach (var key in cases)
        {
            var credit = Settlement(clock, "bank-" + key);
            if (key == "amount") credit = credit with { Amount = 20 };
            if (key == "currency") credit = credit with { Currency = "USD" };
            if (key == "inactive")
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Players SET IsActive = 0 WHERE Id = {actor.Id}");
            var approvalClock = key == "expired" ? new CheckoutClock(clock.Now.AddDays(3)) : clock;
            var outcome = await Verification(db, TestActor.Admin, approvalClock).DecideAsync(requests[key],
                ManualPaymentDecisionKind.Approve, "Matched verified bank credit", credit);
            Assert.True(outcome.Succeeded, $"{key}: {outcome.Error}");
            Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, outcome.Value!.Fulfilment);
            var detail = (await Verification(db, TestActor.Admin, approvalClock).GetAsync(requests[key])).Value!;
            Assert.False(string.IsNullOrEmpty(detail.ReconciliationReason));
            Assert.Equal(credit.Amount, detail.Credit!.Amount);
            Assert.Equal(credit.Currency, detail.Credit.Currency);
            if (key == "inactive")
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Players SET IsActive = 1 WHERE Id = {actor.Id}");
        }
        Assert.Null((await db.LeagueSeatReservations.AsNoTracking().SingleAsync(x => x.Id == extra.Id)).ReleasedAtUtc);
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
        Assert.Equal(cases.Length, await db.BankReceiptClaims.CountAsync());
        Assert.Equal(cases.Length, await db.Payments.CountAsync(p => p.TournamentRegistrationId == null));
        Assert.Equal(cases.Length, await db.Notifications.CountAsync(x => x.Title == "Payment received"));
        Assert.Equal(0, (await new PaymentService(db, TestActor.Admin).GetSummaryAsync()).Value!.CompletedRevenue);
    });

    [LeagueSqlFact]
    public Task VerificationDeduplicatesAcrossTournamentsAndRollsBackIfRegistrationCannotSave() => WithDatabaseAsync(async (db, options) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cups = new[] { PaidCup(data.Game, "receipt-race-one"), PaidCup(data.Game, "receipt-race-two"),
            PaidCup(data.Game, "registration-rollback") };
        db.AddRange(cups);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, cups.Select(t => t.Id).ToArray());
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var one = await SubmitVerificationFixtureAsync(db, data.Players[0], cups[0].Id, clock);
        var two = await SubmitVerificationFixtureAsync(db, data.Players[1], cups[1].Id, clock);
        var rollback = await SubmitVerificationFixtureAsync(db, data.Players[2], cups[2].Id, clock);

        await using var first = new ApplicationDbContext(options);
        await using var second = new ApplicationDbContext(options);
        var credit = Settlement(clock, " Shared-bank-credit ");
        var result = await Task.WhenAll(
            Verification(first, new TestActor("admin-a", true), clock).DecideAsync(one, ManualPaymentDecisionKind.Approve, "Independent statement", credit),
            Verification(second, new TestActor("admin-b", true), clock).DecideAsync(two, ManualPaymentDecisionKind.Approve, "Independent statement",
                credit with { TransactionId = "shared-bank-credit" }));
        Assert.Single(result.Where(x => x.Succeeded));
        Assert.Contains("already claimed", Assert.Single(result.Where(x => !x.Succeeded)).Error);
        Assert.Single(await db.BankReceiptClaims.ToListAsync());
        Assert.Single(await db.ManualPaymentDecisions.ToListAsync());
        Assert.Single(await db.TournamentRegistrations.ToListAsync());

        await db.Database.ExecuteSqlRawAsync("ALTER TABLE TournamentRegistrations WITH NOCHECK ADD CONSTRAINT CK_TestVerificationBlocked CHECK (1 = 0)");
        var failed = await Verification(db, TestActor.Admin, clock).DecideAsync(rollback, ManualPaymentDecisionKind.Approve,
            "Credit present, registration insert fails", Settlement(clock, "rollback-bank-credit"));
        Assert.False(failed.Succeeded);
        Assert.Single(await db.Payments.ToListAsync());
        Assert.Single(await db.ManualPaymentDecisions.ToListAsync());
        Assert.Single(await db.Notifications.ToListAsync());
        Assert.Single(await db.LeagueNotificationOutbox.ToListAsync());
        Assert.Equal(ManualTransferStatus.Submitted, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == rollback)).Status);
        Assert.Null((await db.TournamentEntryHolds.AsNoTracking().SingleAsync(x => x.TournamentId == cups[2].Id)).ReleasedAtUtc);
    });

    [LeagueSqlFact]
    public Task VerificationAndExpiryCannotBothConsumeALeagueSeat() => WithDatabaseAsync(async (db, options) =>
    {
        var data = await SeedAdmissionAsync(db);
        await ConfigureCheckoutAsync(db, [data.Paid.TournamentId]);
        var player = data.Players[0];
        var seatOwner = data.Players[1];
        var tier = await db.LeagueTiers.SingleAsync(x => x.Id == data.Paid.Id);
        tier.Capacity = 1;
        await db.SaveChangesAsync();
        var admitted = await CreateAdmission(db, TestActor.Admin).AdmitAsync(tier.TournamentId, [player.Id], "Initial allocation");
        Assert.True(admitted.Succeeded, admitted.Error);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var request = await SubmitVerificationFixtureAsync(db, player, tier.TournamentId, clock);
        var credit = Settlement(clock, "expiring-league-credit");
        await using var verification = new ApplicationDbContext(options);
        await using var admissionDb = new ApplicationDbContext(options);
        var actor = TestActor.Admin;
        var league = new SqlServerLeagueTransaction(admissionDb);
        // The previous hold has elapsed. Approval and a new admission contend for the same season.
        // Use a clock just after the shortened prior hold, and still before roster lock.
        var newExpiry = clock.Now.AddMinutes(3);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE LeagueSeatReservations SET ExpiresAtUtc = {newExpiry} WHERE PlayerId = {player.Id}");
        var expiredClock = new CheckoutClock(newExpiry.AddSeconds(10));
        var allocator = new AlphaMode.Application.Leagues.LeagueDirectAdmissionService(admissionDb, new LeagueAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants),
            league, AdmissionRegistration(admissionDb, actor), expiredClock);
        var preview = await allocator.PreviewAsync(tier.TournamentId, [seatOwner.Id]);
        Assert.True(preview.Value!.CanAdmit);
        Assert.Equal(1, preview.Value.AvailablePlaces);
        var outcomeTask = Verification(verification, actor, expiredClock).DecideAsync(request, ManualPaymentDecisionKind.Approve,
            "Credit received after seat expiry", credit);
        var addedTask = allocator.AdmitAsync(tier.TournamentId, [seatOwner.Id], "Allocate released seat");
        await Task.WhenAll(outcomeTask, addedTask);
        Assert.True(outcomeTask.Result.Succeeded, outcomeTask.Result.Error);
        var claims = await db.LeagueMemberships.AsNoTracking().Where(x => x.LeagueTierId == tier.Id).ToListAsync();
        Assert.Contains(claims, x => x.PlayerId == player.Id && x.State == LeagueMembershipState.Ended);
        var current = Assert.Single(claims.Where(x => x.State != LeagueMembershipState.Ended));
        if (addedTask.Result.Succeeded)
        {
            Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, outcomeTask.Result.Value!.Fulfilment);
            Assert.Empty(await db.TournamentRegistrations.ToListAsync());
            Assert.Equal(seatOwner.Id, current.PlayerId);
            Assert.Equal(LeagueMembershipState.PendingAdmission, current.State);
        }
        else
        {
            Assert.Contains("only 0 direct places", addedTask.Result.Error);
            Assert.Equal(ManualPaymentFulfilmentStatus.Registered, outcomeTask.Result.Value!.Fulfilment);
            Assert.Equal(player.Id, (await db.TournamentRegistrations.SingleAsync()).PlayerId);
            Assert.Equal(player.Id, current.PlayerId);
            Assert.Equal(LeagueMembershipState.Active, current.State);
        }
        Assert.Single(await db.BankReceiptClaims.ToListAsync());
    });

    [VerificationBrowserFact]
    public Task AdminBrowserVerifiesIndependentBankCredit() => WithDatabaseAsync(async (db, _) =>
    {
        var browser = Environment.GetEnvironmentVariable("ALPHAMODE_MANUAL_VERIFICATION_TEST_BROWSER")!;
        var game = TestData.Game("Verification browser");
        var player = TestData.Player("BrowserReceiptPlayer");
        var cup = PaidCup(game, "verification-browser-cup");
        var lateCup = PaidCup(game, "verification-expired-no-evidence");
        db.AddRange(game, cup, lateCup, player);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id, lateCup.Id]);
        var late = await Checkout(db, player.UserId, new CheckoutClock(DateTimeOffset.UtcNow.AddHours(-26))).IssueAsync(lateCup.Id);
        Assert.True(late.Succeeded, late.Error);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow.AddMinutes(-15));
        var request = await SubmitVerificationFixtureAsync(db, player, cup.Id, clock);

        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!, browser,
            verifyManualPayment: true);
        var persisted = await db.ManualPaymentRequests.AsNoTracking().SingleAsync(r => r.Id == request);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, persisted.FulfilmentStatus);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered,
            (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(r => r.Id == late.Value)).FulfilmentStatus);
        Assert.Equal(2, await db.BankReceiptClaims.CountAsync());
        Assert.Single(await db.ManualTransferSubmissions.ToListAsync());
        Assert.Equal(2, await db.TournamentRegistrations.CountAsync());
    }, useMigrations: true);

    [LeagueSqlFact]
    public Task VerificationRejectsUnverifiedEvidenceAndProtectsAReplacementHoldFromLateSettlement() => WithDatabaseAsync(async (db, _) =>
    {
        var data = await SeedAdmissionAsync(db);
        var cup = PaidCup(data.Game, "verification-late", 1);
        db.Add(cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var player = data.Players[0];
        var rejected = await SubmitVerificationFixtureAsync(db, player, cup.Id, clock);
        var credit = Settlement(clock, "late-old-bank-credit");
        var admin = Verification(db, TestActor.Admin, clock);
        var rejection = await admin.DecideAsync(rejected, ManualPaymentDecisionKind.Reject, "No matching credit in the statement");
        Assert.True(rejection.Succeeded, rejection.Error);
        Assert.Equal(ManualTransferStatus.Rejected, rejection.Value!.Status);
        Assert.Empty(await db.Payments.ToListAsync());
        Assert.NotNull((await db.TournamentEntryHolds.AsNoTracking().SingleAsync()).ReleasedAtUtc);

        var expired = await SubmitVerificationFixtureAsync(db, player, cup.Id, clock);
        clock.Now = clock.Now.AddDays(3);
        var checkout = Checkout(db, player.UserId, clock);
        var fresh = await checkout.IssueAsync(cup.Id);
        Assert.True(fresh.Succeeded, fresh.Error);
        Assert.NotEqual(expired, fresh.Value);
        Assert.Equal(ManualTransferStatus.Expired, (await checkout.GetAsync(expired)).Value!.Status);

        // A real credit discovered after a prior rejection requires reconciliation and must not touch a newer hold.
        var verified = await admin.DecideAsync(rejected, ManualPaymentDecisionKind.Approve, "Credit found in a later statement", credit);
        Assert.True(verified.Succeeded, verified.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, verified.Value!.Fulfilment);
        Assert.Single(await db.TournamentEntryHolds.Where(x => x.ReleasedAtUtc == null).ToListAsync());
        var freshDetails = (await checkout.GetAsync(fresh.Value)).Value!;
        Assert.Equal(ManualTransferStatus.AwaitingTransfer, freshDetails.Status);
        Assert.Empty(freshDetails.AccountNumber);
        Assert.False((await checkout.IssueAsync(cup.Id)).Succeeded);
        Assert.Empty(await db.TournamentRegistrations.ToListAsync());
    });

    private sealed class VerificationBrowserFactAttribute : FactAttribute
    {
        public VerificationBrowserFactAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(ServerVariable)) ||
                string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ALPHAMODE_MANUAL_VERIFICATION_TEST_BROWSER")))
                Skip = "Requires the approved disposable SQL Server instance and an Edge executable.";
        }
    }

    private static Tournament PaidCup(Game game, string name, int capacity = 16)
    {
        var cup = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
        cup.Name = name;
        cup.Slug = name;
        cup.EntryFee = 25;
        cup.MaxPlayers = capacity;
        cup.StartDate = DateTime.UtcNow.AddDays(5);
        cup.EndDate = cup.StartDate.AddDays(1);
        return cup;
    }

    private static async Task<Guid> SubmitVerificationFixtureAsync(ApplicationDbContext db, Player player, Guid tournament, CheckoutClock clock)
    {
        var checkout = Checkout(db, player.UserId, clock);
        var issued = await checkout.IssueAsync(tournament);
        Assert.True(issued.Succeeded, issued.Error);
        clock.Now = clock.Now.AddMinutes(2);
        var submitted = await checkout.SubmitAsync(issued.Value, new("Fixture payer", "Sender Bank", clock.Now.AddMinutes(-1)));
        Assert.True(submitted.Succeeded, submitted.Error);
        return issued.Value;
    }

    private static BankCreditVerification Settlement(CheckoutClock clock, string identifier) =>
        new(identifier, 25, "NGN", clock.Now.AddSeconds(-1), true);

    private static ManualVerificationService Verification(ApplicationDbContext db, TestActor actor, TimeProvider clock) =>
        new(db, new ManualPaymentAuthorization(actor, TestAdministrativeGrants.AllFixtureGrants), new SqlServerTournamentRegistrationLock(db),
            new SqlServerLeagueTransaction(db), AdmissionRegistration(db, actor), clock);
}
