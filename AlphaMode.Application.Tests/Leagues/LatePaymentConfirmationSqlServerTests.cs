using AlphaMode.Application.Payments;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task LateUnsubmittedCreditsCompeteForOneAvailablePlaceWithoutReopeningHolds() => WithDatabaseAsync(async (db, options) =>
    {
        var game = TestData.Game("Late final seat");
        var first = TestData.Player("LateRaceFirst");
        var second = TestData.Player("LateRaceSecond");
        var cup = PaidCup(game, "late-final-seat", 1);
        db.AddRange(game, first, second, cup);
        await db.SaveChangesAsync();
        await ConfigureCheckoutAsync(db, [cup.Id]);

        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var one = await Checkout(db, first.UserId, clock).IssueAsync(cup.Id);
        Assert.True(one.Succeeded, one.Error);
        clock.Now = clock.Now.AddHours(25);
        var two = await Checkout(db, second.UserId, clock).IssueAsync(cup.Id);
        Assert.True(two.Succeeded, two.Error);
        clock.Now = clock.Now.AddHours(25);
        Assert.Equal(1, (await Expiry(db, clock).RunAsync(10)).RequestsExpired);
        var posted = clock.Now.AddMinutes(-1);
        await using var firstDb = new ApplicationDbContext(options);
        await using var secondDb = new ApplicationDbContext(options);

        var approvals = await Task.WhenAll(
            Verification(firstDb, TestActor.Admin, clock).DecideAsync(one.Value, ManualPaymentDecisionKind.Approve,
                "Independently matched bank credit", new("LATE-ONE", 25m, "NGN", posted, true)),
            Verification(secondDb, TestActor.Admin, clock).DecideAsync(two.Value, ManualPaymentDecisionKind.Approve,
                "Independently matched bank credit", new("LATE-TWO", 25m, "NGN", posted, true)));

        Assert.All(approvals, r => Assert.True(r.Succeeded, r.Error));
        Assert.Single(approvals.Where(r => r.Value!.Fulfilment == ManualPaymentFulfilmentStatus.Registered));
        var pending = Assert.Single(approvals.Where(r => r.Value!.Fulfilment == ManualPaymentFulfilmentStatus.ReconciliationRequired));
        Assert.Contains("full", pending.Value!.ReconciliationReason);
        Assert.Single(await db.TournamentRegistrations.ToListAsync());
        Assert.Equal(2, await db.BankReceiptClaims.CountAsync());
        Assert.Equal(2, await db.TournamentEntryHolds.CountAsync(x => x.ReleasedAtUtc != null));
        Assert.Empty(await db.ManualTransferSubmissions.ToListAsync());

        var results = await Verification(db, TestActor.Admin, clock).ListAsync(new(Player: "LateRaceFirst", Status: null), 1, 10);
        Assert.Equal(one.Value, Assert.Single(results.Value!.Items).Id);
        var byUsername = await Verification(db, TestActor.Admin, clock).ListAsync(
            new(Player: second.User.UserName, Status: null), 1, 10);
        Assert.Equal(two.Value, Assert.Single(byUsername.Value!.Items).Id);
    });

    [LeagueSqlFact]
    public Task LateLeaguePaymentKeepsTierOneAdmission() => LateLeaguePaymentKeepsAdmissionAsync(1);

    [LeagueSqlFact]
    public Task LateLeaguePaymentKeepsTierTwoAdmission() => LateLeaguePaymentKeepsAdmissionAsync(2);

    private static Task LateLeaguePaymentKeepsAdmissionAsync(int ordinal) =>
        WithDatabaseAsync(async (db, _) =>
        {
            var game = TestData.Game($"Late league {ordinal}");
            var player = TestData.Player($"LateLeaguePlayer{ordinal}");
            var cup = PaidCup(game, $"late-league-{ordinal}", 2);
            cup.Format = TournamentFormat.League;
            var clock = new CheckoutClock(DateTimeOffset.UtcNow);
            var season = new LeagueSeason { GameId = game.Id, Code = "LATE", Name = "Late credit fixtures", State = LeagueSeasonState.Active };
            var tier = NewTier(season.Id, cup.Id, ordinal);
            tier.Capacity = 2;
            tier.AdmissionMode = LeagueAdmissionMode.Hybrid;
            tier.DirectPlaces = 1;
            tier.QualificationPlaces = 1;
            tier.ScheduledRosterLockAtUtc = clock.Now.AddDays(3);
            db.AddRange(game, player, cup, season, tier);
            await db.SaveChangesAsync();
            await ConfigureCheckoutAsync(db, [cup.Id]);

            var admitted = await CreateAdmission(db, TestActor.Admin).AdmitAsync(cup.Id, [player.Id], "Direct selection");
            Assert.True(admitted.Succeeded, admitted.Error);
            clock.Now = DateTimeOffset.UtcNow.AddMinutes(1);
            var issued = await Checkout(db, player.UserId, clock).IssueAsync(cup.Id);
            Assert.True(issued.Succeeded, issued.Error);
            clock.Now = clock.Now.AddHours(25);
            Assert.Equal(1, (await Expiry(db, clock).RunAsync(10)).RequestsExpired);

            var paid = await Verification(db, TestActor.Admin, clock).DecideAsync(issued.Value, ManualPaymentDecisionKind.Approve,
                "Independently matched late bank credit", new("LATE-LEAGUE-CREDIT", 25m, "NGN", clock.Now.AddMinutes(-1), true));
            Assert.True(paid.Succeeded, paid.Error);
            Assert.Equal(ManualPaymentFulfilmentStatus.Registered, paid.Value!.Fulfilment);
            var archived = Assert.Single(await db.LeagueSeatReservations.ToListAsync());
            Assert.NotNull(archived.ReleasedAtUtc);
            var active = await db.LeagueMemberships.SingleAsync(x => x.State == LeagueMembershipState.Active);
            Assert.Equal(tier.Id, active.LeagueTierId);
            Assert.Equal(LeagueAdmissionSource.DirectSelection, active.AdmissionSource);
            Assert.Single(await db.LeagueMemberships.Where(x => x.State == LeagueMembershipState.Ended).ToListAsync());
        });
}
