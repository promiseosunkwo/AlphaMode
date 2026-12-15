using Microsoft.Extensions.Configuration;
using AlphaMode.Application.Payments;
using AlphaMode.Application.Payments.Services;
using AlphaMode.Application.Tests.Tournaments;
using AlphaMode.Application.Leagues;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.TournamentMatches.Services;
using AlphaMode.Application.TournamentStandings.Services;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infastructure.Persistence;
using AlphaMode.Infrastructure.Persistence;
using AlphaMode.Services;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed partial class LeagueSchemaSqlServerTests
{
    [LeagueSqlFact]
    public Task DecisiveQualificationPlayoffIsAuditedAndDoesNotRatePlayers() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, false);
        var service = Qualification(db);
        var run = await CaptureQualificationAsync(service, seed);
        var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == run);
        Assert.Equal(1, dispute.PlacesAvailable);
        var operation = new QualificationPlayoffRequest(dispute.Id, Guid.NewGuid());
        var created = await CreatePlayoffAsync(service, db, operation);
        Assert.True(created.Succeeded, created.Error);
        Assert.Equal(created.Value, (await CreatePlayoffAsync(service, db, operation)).Value);
        var round = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == created.Value);
        Assert.Equal(TournamentFormat.SingleElimination, round.Format);
        var match = await db.Matches.SingleAsync(x => x.TournamentId == round.TournamentId);
        Assert.False(match.IsRanked);
        var tied = await service.RecordPlayoffScoreAsync(new(round.Id, match.Id, 0, 0, false, null, null), PlayoffProcessor(db));
        Assert.False(tied.Succeeded);
        var score = await service.RecordPlayoffScoreAsync(new(round.Id, match.Id, 0, 0, true, 5, 4), PlayoffProcessor(db));
        Assert.True(score.Succeeded, score.Error);
        var final = await service.FinalizePlayoffAsync(round.Id);
        Assert.True(final.Succeeded, final.Error);
        var awarded = await db.LeagueQualificationPlayoffEntrants.SingleAsync(x => x.PlayoffRoundId == round.Id &&
            x.AwardedQualificationRank != null);
        Assert.Equal(match.PlayerOneId, awarded.PlayerId);
        Assert.Equal(1, awarded.AwardedQualificationRank);
        Assert.Empty(await db.FootballRatingHistories.ToListAsync());
        Assert.Equal(3, await db.Matches.CountAsync(x => x.TournamentId == seed.SourceId));
        Assert.Equal(3, await db.TournamentStandings.CountAsync(x => x.TournamentId == seed.SourceId));
    });

    [LeagueSqlFact]
    public Task RoundRobinQualificationPlayoffRepeatsAStillTiedBoundary() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, true);
        var service = Qualification(db);
        var run = await CaptureQualificationAsync(service, seed);
        var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == run);
        Assert.Equal(2, dispute.PlacesAvailable);
        var round = await CreatePlayoffAsync(service, db, new(dispute.Id, Guid.NewGuid()));
        Assert.True(round.Succeeded, round.Error);
        var stage = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == round.Value);
        Assert.Equal(TournamentFormat.League, stage.Format);
        var matches = await db.Matches.Where(x => x.TournamentId == stage.TournamentId).Select(x => x.Id).ToArrayAsync();
        Assert.Equal(6, matches.Length);
        foreach (var id in matches)
            Assert.True((await service.RecordPlayoffScoreAsync(new(stage.Id, id, 0, 0, false, null, null), PlayoffProcessor(db))).Succeeded);
        var final = await service.FinalizePlayoffAsync(stage.Id);
        Assert.True(final.Succeeded, final.Error);
        Assert.Null((await db.LeagueQualificationDisputes.SingleAsync(x => x.Id == dispute.Id)).ResolvedAtUtc);
        var child = await db.LeagueQualificationDisputes.SingleAsync(x => x.ParentRoundId == stage.Id);
        var further = await CreatePlayoffAsync(service, db, new(child.Id, Guid.NewGuid()));
        Assert.True(further.Succeeded, further.Error);
        Assert.Equal(4, await db.LeagueQualificationPlayoffEntrants.CountAsync(x => x.PlayoffRoundId == further.Value));
        await db.TournamentStandings.Where(x => x.TournamentId == seed.SourceId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Points, 4));
        var review = await service.ReviewStatusAsync(run);
        Assert.True(review.Succeeded, review.Error);
        Assert.Equal(LeagueQualificationRunState.ReviewRequired, review.Value!.State);
        Assert.NotEqual(review.Value.CapturedFingerprint, review.Value.CurrentFingerprint);
        Assert.True((await service.AuthorizeRecaptureAsync(run, review.Value.CurrentFingerprint!, "Verified corrected source table")).Succeeded);
        var next = await service.CaptureAsync(new(seed.SeasonId, seed.TierId, 1, Guid.NewGuid()));
        Assert.True(next.Succeeded, next.Error);
        Assert.Equal(2, await db.LeagueQualificationRuns.CountAsync());
        Assert.Equal(4, await db.LeagueQualificationCandidates.CountAsync(x => x.LeagueQualificationRunId == run));
    });

    [LeagueSqlFact]
    public Task BothRankBoundariesResolveIndependently() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, true);
        var table = await db.TournamentStandings.Where(x => x.TournamentId == seed.SourceId)
            .OrderBy(x => x.Id).ToArrayAsync();
        table[0].Points = table[1].Points = 5;
        table[2].Points = table[3].Points = 1;
        await db.SaveChangesAsync();

        var service = Qualification(db);
        var rule = await service.ConfigureAsync(new(seed.SeasonId, seed.TierId, seed.SourceId, 2, 3, 0));
        Assert.True(rule.Succeeded, rule.Error);
        var capture = await service.CaptureAsync(new(seed.SeasonId, seed.TierId, 1, Guid.NewGuid()));
        Assert.True(capture.Succeeded, capture.Error);
        var disputes = await db.LeagueQualificationDisputes.Where(x => x.LeagueQualificationRunId == capture.Value)
            .OrderBy(x => x.FirstAffectedRank).ToArrayAsync();
        Assert.Equal(2, disputes.Length);
        Assert.Equal((1, 2, (int?)2), (disputes[0].FirstAffectedRank, disputes[0].LastAffectedRank, disputes[0].FirstAwardRank));
        Assert.Equal((3, 4, (int?)3), (disputes[1].FirstAffectedRank, disputes[1].LastAffectedRank, disputes[1].FirstAwardRank));

        for (var i = 0; i < disputes.Length; i++)
        {
            var playoff = await CreatePlayoffAsync(service, db, new(disputes[i].Id, Guid.NewGuid()));
            Assert.True(playoff.Succeeded, playoff.Error);
            var round = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == playoff.Value);
            var match = await db.Matches.SingleAsync(x => x.TournamentId == round.TournamentId);
            Assert.True((await service.RecordPlayoffScoreAsync(new(round.Id, match.Id, 1, 0, false, null, null), PlayoffProcessor(db))).Succeeded);
            Assert.True((await service.FinalizePlayoffAsync(round.Id)).Succeeded);
            Assert.Equal(i + 1, await db.LeagueQualificationDisputes.CountAsync(x => x.LeagueQualificationRunId == capture.Value && x.ResolvedAtUtc != null));
            var award = await db.LeagueQualificationPlayoffEntrants.SingleAsync(x => x.PlayoffRoundId == round.Id && x.AwardedQualificationRank != null);
            Assert.Equal(match.PlayerOneId, award.PlayerId);
        }
    });

    [LeagueSqlFact]
    public Task ReplacementVacancyPreservesFinalizedInitialAward() => VerifyReplacementVacancyAsync(false);

    [LeagueSqlFact]
    public Task IneligibleVacancyWinnerCanBeReviewedWithoutDeletingOfficialResults() => VerifyReplacementVacancyAsync(true);

    [LeagueSqlFact]
    public Task ExpiryOnlyCommitsWithNoReplacementAndIsIdempotent() => VerifyReplacementVacancyAsync(false, expiryOnly: true);

    [LeagueSqlFact]
    public Task BlockedVacancyRetrySurvivesWorkerRestart() => VerifyReplacementVacancyAsync(false, restart: true);

    [LeagueSqlFact]
    public Task SupersededRunVacancyCanBeReboundAfterAuditedRecapture() => VerifyReplacementVacancyAsync(false, recapture: true);

    [LeagueSqlFact]
    public Task ExpiryAndReplacementRaceReleasesTheInvitationExactlyOnce() =>
        VerifyReplacementVacancyAsync(false, concurrentExpiry: true);

    private Task VerifyReplacementVacancyAsync(bool reopen, bool expiryOnly = false, bool restart = false, bool recapture = false,
        bool concurrentExpiry = false) => WithDatabaseAsync(async (db, options) =>
    {
        var seed = await SeedQualificationSourceAsync(db, true);
        var tier = await db.LeagueTiers.SingleAsync(x => x.Id == seed.TierId);
        tier.QualificationPlaces = 1;
        var rows = await db.TournamentStandings.Where(x => x.TournamentId == seed.SourceId).OrderBy(x => x.Id).ToArrayAsync();
        rows[0].Points = rows[1].Points = 5;
        rows[2].Points = rows[3].Points = 1;
        await db.SaveChangesAsync();

        var service = Qualification(db);
        var run = await CaptureQualificationAsync(service, seed with { Places = 1 });
        var original = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == run);
        async Task<(Guid Winner, Guid Loser)> DecideAsync(Guid disputeId)
        {
            var playoff = await CreatePlayoffAsync(service, db, new(disputeId, Guid.NewGuid()));
            Assert.True(playoff.Succeeded, playoff.Error);
            var round = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == playoff.Value);
            var match = await db.Matches.SingleAsync(x => x.TournamentId == round.TournamentId);
            Assert.True((await service.RecordPlayoffScoreAsync(new(round.Id, match.Id, 1, 0, false, null, null), PlayoffProcessor(db))).Succeeded);
            Assert.True((await service.FinalizePlayoffAsync(round.Id)).Succeeded);
            return (match.PlayerOneId!.Value, match.PlayerTwoId!.Value);
        }

        var initial = await DecideAsync(original.Id);
        var season = await db.LeagueSeasons.SingleAsync(x => x.Id == seed.SeasonId);
        season.State = LeagueSeasonState.Active;
        var tournament = await db.Tournaments.SingleAsync(x => x.Id == tier.TournamentId);
        tournament.Status = TournamentStatus.RegistrationOpen;
        tournament.RegistrationOpenDate = DateTime.UtcNow.AddDays(-1);
        tournament.RegistrationDeadline = DateTime.UtcNow.AddDays(6);
        tournament.StartDate = DateTime.UtcNow.AddDays(8);
        tournament.EndDate = DateTime.UtcNow.AddDays(9);
        (await db.Players.SingleAsync(x => x.Id == initial.Loser)).IsActive = false;
        await db.SaveChangesAsync();

        var offer = await service.IssueNextAsync(run, Guid.NewGuid(), false);
        Assert.True(offer.Succeeded, offer.Error);
        var player = await db.Players.SingleAsync(x => x.Id == initial.Winner);
        var actor = new TestActor(player.UserId);
        if (concurrentExpiry)
        {
            var issuedOffer = await db.TournamentInvitations.AsNoTracking().SingleAsync(x => x.Id == offer.Value);
            var clock = new CheckoutClock(issuedOffer.DeadlineAtUtc.AddSeconds(1));
            await using var concurrent = new ApplicationDbContext(options);
            var grants = new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants);
            var expirer = new LeagueQualificationService(db, new SqlServerLeagueTransaction(db), grants, clock);
            var issuer = new LeagueQualificationService(concurrent, new SqlServerLeagueTransaction(concurrent), grants, clock);
            var expiry = expirer.ExpireTierInvitationsAsync(seed.SeasonId, seed.TierId, "Concurrent sweep");
            var issuance = issuer.IssueNextAsync(run, Guid.NewGuid(), true);
            await Task.WhenAll(expiry, issuance);
            Assert.True(expiry.Result.Succeeded, expiry.Result.Error);
            Assert.False(issuance.Result.Succeeded);
            Assert.Contains("official playoff", issuance.Result.Error!, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(LeagueInvitationState.Expired, (await db.TournamentInvitations.AsNoTracking().SingleAsync()).State);
            Assert.Single(await db.AuditLogs.Where(x => x.Action == "LeagueQualificationInvitationExpired").ToListAsync());
            Assert.Single(await db.LeagueQualificationDisputes.Where(x => x.VacancyReservationId != null).ToListAsync());
            return;
        }
        if (expiryOnly)
        {
            var issuedOffer = await db.TournamentInvitations.AsNoTracking().SingleAsync(x => x.Id == offer.Value);
            var clock = new CheckoutClock(issuedOffer.DeadlineAtUtc.AddSeconds(1));
            var denied = new LeagueQualificationService(db, new SqlServerLeagueTransaction(db), new LeagueAuthorization(actor), clock);
            Assert.False((await denied.ExpireTierInvitationsAsync(seed.SeasonId, seed.TierId, "Unauthorized")).Succeeded);
            var expiry = new LeagueQualificationService(db, new SqlServerLeagueTransaction(db),
                new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants), clock);
            var firstExpiry = await expiry.ExpireTierInvitationsAsync(seed.SeasonId, seed.TierId, "Scheduled expiry sweep");
            Assert.True(firstExpiry.Succeeded, firstExpiry.Error);
            Assert.Equal(1, firstExpiry.Value);
            var retry = await expiry.ExpireTierInvitationsAsync(seed.SeasonId, seed.TierId, "Scheduled expiry retry");
            Assert.True(retry.Succeeded, retry.Error);
            Assert.Equal(0, retry.Value);
            Assert.Equal(LeagueInvitationState.Expired, (await db.TournamentInvitations.AsNoTracking().SingleAsync()).State);
            Assert.NotNull((await db.LeagueSeatReservations.AsNoTracking().SingleAsync()).ReleasedAtUtc);
            Assert.Equal(2, await db.AuditLogs.CountAsync(x => x.Action == "LeagueInvitationExpiryRequested"));
            return;
        }
        Assert.True((await service.RespondAsync(offer.Value, false, actor, AdmissionRegistration(db, actor))).Succeeded);
        var released = await db.TournamentInvitations.SingleAsync(x => x.Id == offer.Value);
        if (restart)
        {
            var firstBatch = await service.ProcessInvitationBatchAsync(default);
            Assert.Equal(1, firstBatch.Blocked);
            Assert.Equal(0, firstBatch.Issued);
            await using var restarted = new ApplicationDbContext(options);
            var secondBatch = await Qualification(restarted).ProcessInvitationBatchAsync(default);
            Assert.Equal(0, secondBatch.Blocked);
            Assert.Equal(0, secondBatch.Issued);
            Assert.Single(await restarted.AuditLogs.Where(x => x.Action == "LeagueReplacementDeferred").ToListAsync());
        }
        var operation = Guid.NewGuid();
        Assert.False((await service.IssueNextAsync(run, operation, true)).Succeeded);
        Assert.False((await service.IssueNextAsync(run, operation, true)).Succeeded);
        var vacancy = await db.LeagueQualificationDisputes.SingleAsync(x => x.VacancyReservationId == released.LeagueSeatReservationId);
        var originalRun = run;
        if (recapture)
        {
            await db.TournamentStandings.Where(x => x.TournamentId == seed.SourceId).ExecuteUpdateAsync(x => x.SetProperty(y => y.Points, y => y.Points + 1));
            var review = await service.ReviewStatusAsync(run);
            Assert.True(review.Succeeded, review.Error);
            Assert.Equal(LeagueQualificationRunState.ReviewRequired, review.Value!.State);
            Assert.True((await service.AuthorizeRecaptureAsync(run, review.Value.CurrentFingerprint!, "Corrected source results")).Succeeded);
            var capturedAgain = await service.CaptureAsync(new(seed.SeasonId, seed.TierId, 1, Guid.NewGuid()));
            Assert.True(capturedAgain.Succeeded, capturedAgain.Error);
            run = capturedAgain.Value;
            Assert.False((await service.IssueNextAsync(run, operation, true)).Succeeded);
            var recovered = await service.RecoverVacancyAsync(new(released.LeagueSeatReservationId, run, Guid.NewGuid(),
                "Rebind the vacancy using reviewed source results."));
            Assert.True(recovered.Succeeded, recovered.Error);
            Assert.False((await service.IssueNextAsync(run, operation, true)).Succeeded);
            Assert.NotNull((await db.LeagueQualificationDisputes.AsNoTracking().SingleAsync(x => x.Id == vacancy.Id)).SupersededAtUtc);
            vacancy = await db.LeagueQualificationDisputes.SingleAsync(x => x.VacancyReservationId == released.LeagueSeatReservationId &&
                x.SupersededAtUtc == null);
        }
        var replacement = await DecideAsync(vacancy.Id);
        if (reopen)
        {
            (await db.Players.SingleAsync(x => x.Id == replacement.Winner)).IsActive = false;
            await db.SaveChangesAsync();
            var recovery = new QualificationVacancyRecoveryInput(released.LeagueSeatReservationId, run, Guid.NewGuid(),
                "The official replacement winner was suspended before issuance.");
            var recovered = await service.RecoverVacancyAsync(recovery);
            Assert.True(recovered.Succeeded, recovered.Error);
            Assert.Equal(recovered.Value, (await service.RecoverVacancyAsync(recovery)).Value);
            Assert.NotNull((await db.LeagueQualificationDisputes.AsNoTracking().SingleAsync(x => x.Id == vacancy.Id)).SupersededAtUtc);
            Assert.Single(await db.LeagueQualificationVacancyRecoveries.ToListAsync());
        }
        var issued = await service.IssueNextAsync(run, operation, true);
        Assert.True(issued.Succeeded, issued.Error);
        Assert.Equal(issued.Value, (await service.IssueNextAsync(run, operation, true)).Value);
        var next = await db.TournamentInvitations.SingleAsync(x => x.Id == issued.Value);
        Assert.Equal(released.LeagueSeatReservationId, next.ReplacesReservationId);
        Assert.Equal(reopen ? replacement.Loser : replacement.Winner, (await db.LeagueSeatReservations.SingleAsync(x => x.Id == next.LeagueSeatReservationId)).PlayerId);
        Assert.Equal(2, await db.LeagueQualificationDisputes.CountAsync(x => (x.LeagueQualificationRunId == run || x.LeagueQualificationRunId == originalRun) && x.ResolvedAtUtc != null));
        Assert.Equal(2, await db.LeagueQualificationPlayoffEntrants.CountAsync(x => x.AwardedQualificationRank != null));
    });

    [LeagueSeasonBrowserFact]
    public Task QualificationBrowserShowsDecisivePlayoffAndProtectsAdminRoute() => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, false);
        var source = await db.Tournaments.SingleAsync(x => x.Id == seed.SourceId);
        source.Name = "League qualification browser source";
        await db.SaveChangesAsync();
        await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
            Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")!,
            qualificationPath: $"/admin/league-seasons/{seed.SeasonId}/qualification/{seed.TierId}");
        Assert.Single(await db.LeagueQualificationPlayoffEntrants.Where(x => x.AwardedQualificationRank != null).ToListAsync());
    }, useMigrations: true);

    [LeagueSqlFact]
    public Task AcceptedFreeQualificationOfferCreatesMembershipAndVisibleNotification() =>
        VerifyQualificationOfferAsync(paid: false);

    [LeagueSqlFact]
    public Task AcceptedPaidQualificationOfferUsesIndependentBankVerification() =>
        VerifyQualificationOfferAsync(paid: true);

    [LeagueSqlFact]
    public Task PaidTierTwoPlayerCanRetainMembershipWithoutChangingSettlement() => VerifyPaidTierTwoDecisionAsync(null);

    [LeagueSqlFact]
    public Task PaidTransferToFreeTierCreatesFullRefund() => VerifyPaidTierTwoDecisionAsync(0m);

    [LeagueSqlFact]
    public Task PaidTransferAtEqualFeeCarriesCredit() => VerifyPaidTierTwoDecisionAsync(25m);

    [LeagueSqlFact]
    public Task PaidTransferAtLowerFeeCreatesPartialRefundObligation() => VerifyPaidTierTwoDecisionAsync(15m);

    [LeagueSqlFact]
    public Task PaidTransferAtHigherFeeRequiresVerifiedTopUp() => VerifyPaidTierTwoDecisionAsync(35m);

    [LeagueSqlFact]
    public Task PaidTransferExpiredTopUpReconcilesWithoutMovingMembership() => VerifyPaidTierTwoDecisionAsync(35m, late: true);

    [LeagueSqlFact]
    public Task PaidTransferRejectsCorrectedQualificationSource() => VerifyPaidTierTwoDecisionAsync(25m, corrected: true);

    [LeagueSqlFact]
    public Task PaidTransferRollsBackAfterMembershipWrite() => VerifyPaidTierTwoDecisionAsync(15m, rollback: true);

    [LeagueSeasonBrowserFact]
    public Task PaidTransferBrowserCompletesPlayerAndAdministratorActions() => VerifyPaidTierTwoDecisionAsync(25m, browser: true);

    [LeagueSqlFact]
    public Task PaidTransferCannotRaceACommittedSourceFixture() => VerifyPaidTierTwoDecisionAsync(25m, fixtureRace: true);

    [LeagueSqlFact]
    public Task StaleQualificationPreventsTopUpInstructionsAndSubmission() => VerifyPaidTierTwoDecisionAsync(35m, staleCheckout: true);

    [LeagueSqlFact]
    public Task ActivatedSeasonRetainsPaidTierTwoAndReoffersTierOne() => VerifyPaidTierTwoDecisionAsync(null, activate: true);

    [LeagueSqlFact]
    public Task ActivatedHybridCompletesPaidTransferThroughFixtures() => VerifyPaidTierTwoDecisionAsync(25m, activate: true);

    [LeagueSqlFact]
    public Task ActivatedHybridCompletesRefundOnlyTransferThroughFixtures() => VerifyPaidTierTwoDecisionAsync(0m, activate: true);

    [LeagueSqlFact]
    public Task ActivatedHybridCompletesLowerFeeTransferThroughFixtures() => VerifyPaidTierTwoDecisionAsync(15m, activate: true);

    [LeagueSqlFact]
    public Task ActivatedHybridCompletesTopUpTransferThroughFixtures() => VerifyPaidTierTwoDecisionAsync(35m, activate: true);

    private Task VerifyPaidTierTwoDecisionAsync(decimal? fee, bool late = false, bool corrected = false, bool rollback = false, bool browser = false,
        bool fixtureRace = false, bool staleCheckout = false, bool activate = false) => WithDatabaseAsync(async (db, options) =>
    {
        var seed = await SeedQualificationSourceAsync(db, false);
        var service = Qualification(db);
        var run = await CaptureQualificationAsync(service, seed);
        var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == run);
        var playoff = await CreatePlayoffAsync(service, db, new(dispute.Id, Guid.NewGuid()));
        Assert.True(playoff.Succeeded, playoff.Error);
        var round = await db.LeagueQualificationPlayoffRounds.SingleAsync(x => x.Id == playoff.Value);
        var decidingMatch = await db.Matches.SingleAsync(x => x.TournamentId == round.TournamentId);
        Assert.True((await service.RecordPlayoffScoreAsync(new(round.Id, decidingMatch.Id, 1, 0, false, null, null),
            PlayoffProcessor(db))).Succeeded);
        Assert.True((await service.FinalizePlayoffAsync(round.Id)).Succeeded);
        var player = await db.Players.SingleAsync(x => x.Id == decidingMatch.PlayerOneId);
        var identity = new TestActor(player.UserId);
        var season = await db.LeagueSeasons.SingleAsync(x => x.Id == seed.SeasonId);
        var destination = await db.LeagueTiers.SingleAsync(x => x.Id == seed.TierId);
        var target = await db.Tournaments.SingleAsync(x => x.Id == destination.TournamentId);
        var game = await db.Games.SingleAsync(x => x.Id == season.GameId);
        var source = TestData.Tournament(game, TournamentStatus.RegistrationOpen);
        source.Format = TournamentFormat.League;
        source.Slug = "paid-tier-two-retention";
        source.EntryFee = 25m;
        var lower = NewTier(season.Id, source.Id, 2);
        lower.AdmissionMode = LeagueAdmissionMode.AdminManaged;
        lower.DirectPlaces = lower.Capacity;
        lower.QualificationPlaces = 0;
        foreach (var competition in new[] { target, source })
        {
            competition.Status = TournamentStatus.RegistrationOpen;
            competition.RegistrationOpenDate = DateTime.UtcNow.AddDays(-1);
            competition.RegistrationDeadline = DateTime.UtcNow.AddDays(6);
            competition.StartDate = DateTime.UtcNow.AddDays(8);
            competition.EndDate = DateTime.UtcNow.AddDays(9);
        }
        if (activate)
        {
            season.State = LeagueSeasonState.Draft;
            target.Status = source.Status = TournamentStatus.Draft;
            destination.AdmissionMode = LeagueAdmissionMode.Hybrid;
            destination.Capacity = 2;
            destination.DirectPlaces = 1;
        }
        else season.State = LeagueSeasonState.Active;
        db.AddRange(source, lower);
        await db.SaveChangesAsync();
        if (fee.HasValue)
        {
            target.EntryFee = fee.Value;
            await db.SaveChangesAsync();
        }
        await ConfigureCheckoutAsync(db, fee > 0m ? [source.Id, target.Id] : [source.Id]);
        LeagueSeasonManagementService? seasonService = null;
        TournamentLifecycleService? lifecycle = null;
        if (activate)
        {
            var locks = new SqlServerLeagueTransaction(db);
            var registrationLock = new SqlServerTournamentRegistrationLock(db);
            var qualificationOptions = new QualificationOptions(false);
            var configuration = new Microsoft.Extensions.Configuration.ConfigurationBuilder()
                .AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["LeagueQualificationActivation:Enabled"] = "true",
                    ["LeagueQualificationActivation:AllowedCatalog"] = db.Database.GetDbConnection().Database
                }).Build();
            var gate = new DevelopmentLeagueQualificationActivationGate(new ActivationEnvironment(), configuration, db);
            seasonService = new(db, locks, new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants),
                new TournamentService(db, qualificationOptions, registrationLock, TestActor.Admin), TimeProvider.System, gate, service);
            var activation = await seasonService.ActivateAsync(season.Id);
            Assert.True(activation.Succeeded, activation.Error);
            lifecycle = new(db, new TournamentReadinessService(db), qualificationOptions, registrationLock, TestActor.Admin, locks);
            Assert.True((await lifecycle.PublishAsync(source.Id)).Succeeded);
            Assert.True((await lifecycle.PublishAsync(target.Id)).Succeeded);
        }
        var admission = await CreateAdmission(db, TestActor.Admin).AdmitAsync(source.Id, [player.Id], "Original paid admission");
        Assert.True(admission.Succeeded, admission.Error);
        var clock = new CheckoutClock(DateTimeOffset.UtcNow);
        var requestId = await SubmitVerificationFixtureAsync(db, player, source.Id, clock);
        if (browser)
        {
            var revisionId = await db.ManualPaymentRequests.Where(x => x.Id == requestId)
                .Select(x => x.ReceivingBankAccountRevisionId).SingleAsync();
            var ownershipService = new ReceivingAccountOwnershipService(db,
                new ManualPaymentAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants), TimeProvider.System);
            var operating = await ownershipService.AddEntityAsync("Browser Operating Entity", "RC-BROWSER-001");
            Assert.True(operating.Succeeded, operating.Error);
            var attest = await ownershipService.VerifyAsync(revisionId, operating.Value,
                "Bank account registration evidence", "BROWSER-OWN");
            Assert.True(attest.Succeeded, attest.Error);
            await AdminRoutesHttpTests.VerifyPagingBrowserAsync(db, db.Database.GetConnectionString()!,
                Environment.GetEnvironmentVariable("ALPHAMODE_LEAGUE_SEASON_TEST_BROWSER")!,
                prepareCheckoutPlayer: async email =>
                {
                    var user = await db.Users.SingleAsync(x => x.Email == email);
                    var owned = await db.Players.SingleAsync(x => x.Id == player.Id);
                    owned.UserId = user.Id;
                    await db.SaveChangesAsync();
                }, qualificationPath: $"/admin/league-seasons/{seed.SeasonId}/qualification/{seed.TierId}", verifyPaidTransfer: true);

            var admin = await db.Users.Where(x => x.UserName == "paging-admin@example.test").Select(x => x.Id).SingleAsync();
            Assert.False(await db.UserClaims.AnyAsync(x => x.UserId == admin &&
                x.ClaimType == DatabaseAdministrativeGrantReader.ClaimType &&
                (x.ClaimValue == "Payments.VerifyTransfers" || x.ClaimValue == "Payments.ApprovePaidLeagueTransfers" ||
                 x.ClaimValue == "Payments.ReconcileReceipts")));
            var receipt = Assert.Single(await db.BankReceiptClaims.AsNoTracking().ToListAsync());
            var terms = Assert.Single(await db.PaidLeagueTransferTerms.AsNoTracking().ToListAsync());
            Assert.Equal(admin, receipt.VerifiedByAdminId);
            Assert.Equal(admin, terms.ApprovedBy);
            Assert.Equal(SettlementProvenance.IndependentlyVerifiedBank, receipt.SettlementProvenance);
            Assert.Equal(receipt.Id, terms.OriginalReceiptId);
            Assert.Equal(25m, terms.CreditAllocation);
            Assert.NotNull(terms.ConsentedAtUtc);
            Assert.NotNull(terms.CommittedAtUtc);
            Assert.Equal(destination.Id, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active)).LeagueTierId);
            var payment = Assert.Single(await db.Payments.AsNoTracking().ToListAsync());
            Assert.Equal(receipt.PaymentId, payment.Id);
            Assert.Equal(25m, payment.Amount);
            return;
        }
        var verification = await Verification(db, TestActor.Admin, clock).DecideAsync(requestId, ManualPaymentDecisionKind.Approve,
            "Checked the bank statement", Settlement(clock, "retain-tier-two"));
        Assert.True(verification.Succeeded, verification.Error);
        Assert.Equal(ManualPaymentFulfilmentStatus.Registered, verification.Value!.Fulfilment);
        var request = await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == requestId);
        var originalReceipt = await db.BankReceiptClaims.AsNoTracking().SingleAsync(x => x.ManualPaymentRequestId == requestId);
        var membership = await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.LeagueTierId == lower.Id);
        var offer = await service.IssueNextAsync(run, Guid.NewGuid(), false);
        Assert.True(offer.Succeeded, offer.Error);
        Assert.True(Assert.Single((await service.InboxAsync(identity)).Value!).HasPaidTierTwoPlace);
        var registration = AdmissionRegistration(db, identity);
        if (fee is { } destinationFee)
        {
            var finance = new ManualPaymentAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants);
            Assert.False((await service.RequestPaidTransferAsync(offer.Value, new TestActor("unrelated"))).Succeeded);
            var transfer = await service.RequestPaidTransferAsync(offer.Value, identity);
            Assert.True(transfer.Succeeded, transfer.Error);
            Assert.Equal(transfer.Value, (await service.RequestPaidTransferAsync(offer.Value, identity)).Value);
            Assert.False((await service.ApprovePaidTransferAsync(offer.Value, 0, "Unauthorized",
                new ManualPaymentAuthorization(identity, TestAdministrativeGrants.AllFixtureGrants))).Succeeded);
            Assert.False((await service.ApprovePaidTransferAsync(offer.Value, 0, "Missing ownership", finance)).Succeeded);
            var ownership = new ReceivingAccountOwnershipService(db,
                new ManualPaymentAuthorization(new TestActor("independent-ownership-admin", true), TestAdministrativeGrants.AllFixtureGrants), TimeProvider.System);
            var entity = await ownership.AddEntityAsync("AlphaMode Operations", "RC-TEST-001");
            Assert.True(entity.Succeeded, entity.Error);
            var verified = await ownership.VerifyAsync(request.ReceivingBankAccountRevisionId, entity.Value, "Independent check", "OWN-001");
            Assert.True(verified.Succeeded, verified.Error);
            if (destinationFee > 0)
            {
                var destinationRevision = await db.TournamentManualPaymentSettings.Where(x => x.TournamentId == target.Id)
                    .Select(x => x.ReceivingBankAccountRevisionId).SingleAsync();
                if (destinationRevision != request.ReceivingBankAccountRevisionId)
                {
                    var destinationOwnership = await ownership.VerifyAsync(destinationRevision, entity.Value, "Independent check", "OWN-002");
                    Assert.True(destinationOwnership.Succeeded, destinationOwnership.Error);
                }
            }
            var preview = await service.PreviewPaidTransferAsync(offer.Value, finance);
            Assert.True(preview.Succeeded, preview.Error);
            var approved = await service.ApprovePaidTransferAsync(offer.Value, 0, "Approved exact terms", finance, preview.Value);
            Assert.True(approved.Succeeded, approved.Error);
            var revision = await service.ApprovePaidTransferAsync(offer.Value, 1, "Revised approval", finance, preview.Value);
            Assert.True(revision.Succeeded, revision.Error);
            Assert.False((await service.AcceptPaidTransferTermsAsync(offer.Value, approved.Value, identity, registration)).Succeeded);
            var workspace = await service.GetPaidTransfersAsync(identity, finance, false);
            Assert.True(workspace.Succeeded, workspace.Error);
            Assert.Equal(revision.Value, Assert.Single(workspace.Value!).TermsId);
            Assert.True((await ownership.RevokeAsync(verified.Value, "Recheck the account")).Succeeded);
            Assert.False((await service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration)).Succeeded);
            Assert.True((await ownership.VerifyAsync(request.ReceivingBankAccountRevisionId, entity.Value, "Independent recheck", "OWN-003")).Succeeded);
            if (corrected)
            {
                var standings = await db.TournamentStandings.FirstAsync(x => x.TournamentId == seed.SourceId);
                standings.Points += 3;
                await db.SaveChangesAsync();
                var invalid = await service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration);
                Assert.False(invalid.Succeeded);
                Assert.Contains("review", invalid.Error!);
                Assert.Equal(membership.Id, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active)).Id);
                return;
            }
            if (fixtureRace)
            {
                var opponent = await db.Players.AsNoTracking().SingleAsync(x => x.Id == decidingMatch.PlayerTwoId);
                await using var writer = new ApplicationDbContext(options);
                var locked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var fixtureWrite = new SqlServerLeagueTransaction(writer).ExecuteAsync(season.Id, [source.Id], async ct =>
                {
                    var fixture = TestData.Match(game, player, opponent, source, MatchStatus.Scheduled);
                    writer.Entry(fixture).State = EntityState.Added;
                    writer.Entry(fixture.Score!).State = EntityState.Added;
                    await writer.SaveChangesAsync(ct);
                    locked.TrySetResult();
                    await release.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                    return AlphaMode.Application.Common.Models.Result<bool>.Success(true);
                });
                await locked.Task.WaitAsync(TimeSpan.FromSeconds(10));
                var racingTransfer = service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration);
                release.TrySetResult();
                Assert.True((await fixtureWrite).Succeeded);
                var blocked = await racingTransfer;
                Assert.False(blocked.Succeeded);
                Assert.Contains("fixtures", blocked.Error!);
                Assert.Equal(membership.Id, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active)).Id);
                Assert.False(await db.PaidLeagueTransferTerms.AnyAsync(x => x.CommittedAtUtc != null));
                return;
            }
            if (rollback)
            {
                await db.Database.ExecuteSqlRawAsync("""
                    CREATE TRIGGER dbo.FailPaidLeagueTransfer ON dbo.AuditLogs AFTER INSERT AS
                    IF EXISTS (SELECT 1 FROM inserted WHERE [Action] = 'PaidTierTransferCompleted')
                        THROW 51031, 'Injected disposable transfer failure.', 1;
                    """);
                try
                {
                    await Assert.ThrowsAsync<DbUpdateException>(() =>
                        service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration));
                    Assert.Equal(membership.Id, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active)).Id);
                    Assert.Empty(await db.ManualPaymentReconciliationCases.ToListAsync());
                    Assert.False(await db.PaidLeagueTransferTerms.AnyAsync(x => x.CommittedAtUtc != null));
                }
                finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.FailPaidLeagueTransfer"); }
            }
            var accepted = await service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration);
            Assert.True(accepted.Succeeded, accepted.Error);
            if (destinationFee > 25m)
            {
                Assert.Equal("TopUp", accepted.Message);
                var checkout = await Checkout(db, player.UserId, TimeProvider.System).GetAsync(accepted.Value);
                Assert.True(checkout.Succeeded, checkout.Error);
                var topup = await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == accepted.Value);
                if (staleCheckout)
                {
                    var row = await db.TournamentStandings.FirstAsync(x => x.TournamentId == seed.SourceId);
                    row.Points += 4;
                    await db.SaveChangesAsync();
                    var paymentCheckout = Checkout(db, player.UserId, TimeProvider.System);
                    var stale = await paymentCheckout.GetAsync(topup.Id);
                    Assert.True(stale.Succeeded, stale.Error);
                    Assert.Empty(stale.Value!.Bank);
                    var submission = await paymentCheckout.SubmitAsync(topup.Id,
                        new ManualTransferEvidence("Player", "Bank", DateTimeOffset.UtcNow.AddMinutes(-1)));
                    Assert.False(submission.Succeeded);
                    Assert.Contains("review", submission.Error!, StringComparison.OrdinalIgnoreCase);
                    Assert.False(await db.ManualTransferSubmissions.AnyAsync(x => x.ManualPaymentRequestId == topup.Id));
                    return;
                }
                if (late)
                {
                    var expiredClock = new CheckoutClock(topup.PaymentDeadlineUtc.AddDays(5));
                    var expiredService = new LeagueQualificationService(db, new SqlServerLeagueTransaction(db),
                        new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants), expiredClock);
                    await expiredService.ProcessInvitationBatchAsync(default);
                    var lateDecision = await Verification(db, TestActor.Admin, expiredClock).DecideAsync(topup.Id,
                        ManualPaymentDecisionKind.Approve, "Independently verified late credit", Settlement(expiredClock, "LATE-TRANSFER-TOPUP") with
                        { Amount = 10m, PostedAt = topup.PaymentDeadlineUtc.AddHours(1) });
                    Assert.True(lateDecision.Succeeded, lateDecision.Error);
                    Assert.Equal(ManualPaymentFulfilmentStatus.ReconciliationRequired, lateDecision.Value!.Fulfilment);
                    Assert.False((await expiredService.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration)).Succeeded);
                    Assert.Equal(LeagueTransferState.Expired, (await db.LeagueTransferRequests.AsNoTracking().SingleAsync()).State);
                    Assert.Equal(membership.Id, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active)).Id);
                    return;
                }
                var currentCheckout = Checkout(db, player.UserId, TimeProvider.System);
                var evidence = new ManualTransferEvidence("Player", "Original sender bank", DateTimeOffset.UtcNow.AddMinutes(-1));
                Assert.True((await currentCheckout.SubmitAsync(topup.Id, evidence)).Succeeded);
                var review = await Verification(db, TestActor.Admin, TimeProvider.System).DecideAsync(topup.Id,
                    ManualPaymentDecisionKind.RequestInformation, "Sender clarification required", playerMessage: "Confirm the sender bank.");
                Assert.True(review.Succeeded, review.Error);
                Assert.False((await currentCheckout.GetAsync(topup.Id)).Value!.RequiresReview);
                Assert.True((await currentCheckout.SubmitAsync(topup.Id, evidence with { SenderBank = "Clarified sender bank" })).Succeeded);
                var topUpDecision = await Verification(db, TestActor.Admin, TimeProvider.System).DecideAsync(topup.Id,
                    ManualPaymentDecisionKind.Approve, "Independent top-up confirmation", Settlement(clock, "TRANSFER-TOPUP") with
                    { Amount = 10m, PostedAt = topup.IssuedAtUtc });
                Assert.True(topUpDecision.Succeeded, topUpDecision.Error);
                Assert.Empty(await db.LeagueMemberships.Where(x => x.LeagueTierId == destination.Id).ToListAsync());
                await using var second = new ApplicationDbContext(options);
                var attempts = await Task.WhenAll(service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration),
                    Qualification(second).AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, AdmissionRegistration(second, identity)));
                Assert.All(attempts, x => Assert.True(x.Succeeded, x.Error));
                Assert.Equal(attempts[0].Value, attempts[1].Value);
                accepted = attempts[0];
                Assert.True(accepted.Succeeded, accepted.Error);
            }
            Assert.Equal("Transferred", accepted.Message);
            Assert.Equal(accepted.Value, (await service.AcceptPaidTransferTermsAsync(offer.Value, revision.Value, identity, registration)).Value);
            var active = await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.State == LeagueMembershipState.Active);
            Assert.Equal(destination.Id, active.LeagueTierId);
            Assert.Equal(accepted.Value, active.TournamentRegistrationId);
            var stored = await db.PaidLeagueTransferTerms.AsNoTracking().SingleAsync(x => x.Id == revision.Value);
            Assert.Equal(Math.Min(25m, destinationFee), stored.CreditAllocation);
            Assert.Equal(Math.Max(0m, 25m - destinationFee), stored.RefundObligation);
            Assert.Equal(request.TournamentRegistrationId, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == requestId)).TournamentRegistrationId);
            Assert.Equal(originalReceipt.PaymentId, (await db.BankReceiptClaims.AsNoTracking().SingleAsync(x => x.Id == originalReceipt.Id)).PaymentId);
            Assert.Equal(destinationFee > 25m ? 2 : 1, await db.BankReceiptClaims.CountAsync());
            if (stored.RefundObligation > 0)
            {
                var refundCase = await db.ManualPaymentReconciliationCases.AsNoTracking().SingleAsync();
                Assert.Equal(stored.Id, refundCase.PaidLeagueTransferTermsId);
                var refundClock = new CheckoutClock(originalReceipt.BankPostedAt.AddHours(1));
                var reconciliation = Reconciliation(db, TestActor.Admin, refundClock);
                var detail = await reconciliation.GetAsync(originalReceipt.Id);
                Assert.True(detail.Succeeded, detail.Error);
                Assert.Equal(stored.RefundObligation, detail.Value!.Remaining);
                var bankRefund = new RecordedBankRefund("000111", null, "TRANSFER-DEBIT-1", 5m, "NGN",
                    refundClock.Now, true, "1122334455");
                var refund = await reconciliation.DecideAsync(originalReceipt.Id, ManualPaymentReconciliationAction.RecordRefund,
                    "Confirmed external debit", detail.Value.Version, bankRefund);
                Assert.True(refund.Succeeded, refund.Error);
                var after = (await reconciliation.GetAsync(originalReceipt.Id)).Value!;
                Assert.Equal(5m, after.Refunded);
                Assert.Equal(stored.RefundObligation - 5m, after.Remaining);
                Assert.False((await reconciliation.DecideAsync(originalReceipt.Id, ManualPaymentReconciliationAction.RecordRefund,
                    "Duplicate external debit", after.Version, bankRefund)).Succeeded);
                Assert.False((await reconciliation.DecideAsync(originalReceipt.Id, ManualPaymentReconciliationAction.RecordRefund,
                    "Excess external debit", after.Version, bankRefund with { TransactionReference = "TRANSFER-DEBIT-2", Amount = stored.RefundObligation })).Succeeded);
                var totals = Assert.Single((await reconciliation.TotalsAsync()).Value!);
                Assert.Equal(25m, totals.Verified);
                Assert.Equal(destinationFee, totals.Fulfilled);
                Assert.Equal(after.Remaining, totals.OutstandingRefunds);
            }
            if (activate)
            {
                var additional = await db.Players.SingleAsync(x => x.Id == decidingMatch.PlayerTwoId);
                var direct = await CreateAdmission(db, TestActor.Admin).AdmitAsync(target.Id, [additional.Id], "Hybrid direct allocation");
                Assert.True(direct.Succeeded, direct.Error);
                if (destinationFee > 0m)
                {
                    var additionalPayment = await SubmitVerificationFixtureAsync(db, additional, target.Id, clock);
                    var directCredit = await Verification(db, TestActor.Admin, clock).DecideAsync(additionalPayment,
                        ManualPaymentDecisionKind.Approve, "Independent bank credit",
                        Settlement(clock, "hybrid-direct-credit") with { Amount = destinationFee });
                    Assert.True(directCredit.Succeeded, directCredit.Error);
                    Assert.Equal(ManualPaymentFulfilmentStatus.Registered, directCredit.Value!.Fulfilment);
                }
                var window = await db.Tournaments.SingleAsync(x => x.Id == target.Id);
                window.RegistrationDeadline = DateTime.UtcNow.AddMinutes(-5);
                window.StartDate = DateTime.UtcNow.AddMinutes(15);
                await db.SaveChangesAsync();
                Assert.Equal(TournamentStatus.Upcoming, (await lifecycle!.SynchroniseStatusAsync(target.Id)).Value);
                var registrations = await db.TournamentRegistrations.AsNoTracking().Where(x => x.TournamentId == target.Id).ToListAsync();
                Assert.Equal(2, registrations.Count);
                foreach (var entry in registrations)
                {
                    var ownerId = await db.Players.Where(x => x.Id == entry.PlayerId).Select(x => x.UserId).SingleAsync();
                    var checkedIn = await AdmissionRegistration(db, new TestActor(ownerId)).PlayerCheckInAsync(entry.Id, ownerId);
                    Assert.True(checkedIn.Succeeded, checkedIn.Error);
                }
                var roster = (await seasonService!.GetAsync(season.Id)).Value!.Tiers[0];
                Assert.True((await seasonService.LockAsync(season.Id, destination.Id, roster.Revision)).Succeeded);
                var fixtureService = new AlphaMode.Application.TournamentFixtures.Services.TournamentFixtureService(db,
                    new TournamentStandingsQueryService(db), actor: TestActor.Admin, leagueTransaction: new SqlServerLeagueTransaction(db));
                var generated = await fixtureService.GenerateAsync(target.Id);
                Assert.True(generated.Succeeded, generated.Error);
            }
            return;
        }

        Assert.False((await service.RespondAsync(offer.Value, false, new TestActor("unrelated"), registration,
            retainReason: "Attempt by another player")).Succeeded);
        Assert.False((await service.RespondAsync(offer.Value, false, identity, registration)).Succeeded);
        Assert.False((await service.RespondAsync(offer.Value, true, identity, registration)).Succeeded);
        Assert.True((await service.RespondAsync(offer.Value, false, identity, registration, retainReason: "Keep my Tier 2 team")).Succeeded);
        Assert.True((await service.RespondAsync(offer.Value, false, identity, registration, retainReason: "Retry")).Succeeded);
        var invitation = await db.TournamentInvitations.AsNoTracking().SingleAsync(x => x.Id == offer.Value);
        Assert.Equal(membership.Id, invitation.PaidSourceMembershipId);
        Assert.Equal(LeagueInvitationState.Declined, invitation.State);
        Assert.NotNull((await db.LeagueSeatReservations.AsNoTracking().SingleAsync(x => x.Id == invitation.LeagueSeatReservationId)).ReleasedAtUtc);
        Assert.Equal(LeagueMembershipState.Active, (await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.Id == membership.Id)).State);
        Assert.Equal(request.TournamentRegistrationId, (await db.ManualPaymentRequests.AsNoTracking().SingleAsync(x => x.Id == requestId)).TournamentRegistrationId);
        Assert.Equal(originalReceipt.Id, (await db.BankReceiptClaims.AsNoTracking().SingleAsync()).Id);
        Assert.Single(await db.AuditLogs.Where(x => x.Action == "PaidTierTwoRetained").ToListAsync());
        Assert.Single(await db.Notifications.Where(x => x.UserId == player.UserId && x.Message.Contains("was declined")).ToListAsync());
        Assert.True((await service.IssueNextAsync(run, Guid.NewGuid(), true)).Succeeded);
    }, useMigrations: activate || browser);

    private Task VerifyQualificationOfferAsync(bool paid) => WithDatabaseAsync(async (db, _) =>
    {
        var seed = await SeedQualificationSourceAsync(db, false);
        var service = Qualification(db);
        var run = await CaptureQualificationAsync(service, seed);
        var dispute = await db.LeagueQualificationDisputes.SingleAsync(x => x.LeagueQualificationRunId == run);
        var playoff = await CreatePlayoffAsync(service, db, new(dispute.Id, Guid.NewGuid()));
        Assert.True(playoff.Succeeded, playoff.Error);
        var official = await db.LeagueQualificationPlayoffRounds.FindAsync(playoff.Value);
        var match = await db.Matches.SingleAsync(x => x.TournamentId == official!.TournamentId);
        Assert.True((await service.RecordPlayoffScoreAsync(new(playoff.Value, match.Id, 1, 0, false, null, null), PlayoffProcessor(db))).Succeeded);
        Assert.True((await service.FinalizePlayoffAsync(playoff.Value)).Succeeded);
        // Exercise issuance and acceptance on a model-created disposable catalog with a verified Active setup.
        var season = await db.LeagueSeasons.FindAsync(seed.SeasonId);
        season!.State = LeagueSeasonState.Active;
        var tier = await db.LeagueTiers.FindAsync(seed.TierId);
        var tournament = await db.Tournaments.FindAsync(tier!.TournamentId);
        tournament!.Status = TournamentStatus.RegistrationOpen;
        tournament.StartDate = DateTime.UtcNow.AddDays(8);
        tournament.EndDate = DateTime.UtcNow.AddDays(9);
        tournament.RegistrationOpenDate = DateTime.UtcNow.AddDays(-1);
        tournament.RegistrationDeadline = DateTime.UtcNow.AddDays(6);
        tournament.EntryFee = paid ? 25m : 0m;
        await db.SaveChangesAsync();
        if (paid) await ConfigureCheckoutAsync(db, [tournament.Id]);
        var operation = Guid.NewGuid();
        var issuance = await service.IssueNextAsync(run, operation, false);
        Assert.True(issuance.Succeeded, issuance.Error);
        Assert.Equal(issuance.Value, (await service.IssueNextAsync(run, operation, false)).Value);
        var winner = await db.Players.FindAsync(match.PlayerOneId!.Value);
        var identity = new TestActor(winner!.UserId);
        Assert.Single((await service.InboxAsync(identity)).Value!);
        Assert.Empty((await service.InboxAsync(new TestActor("unrelated"))).Value!);
        Assert.False((await service.RespondAsync(issuance.Value, true, new TestActor("unrelated"),
            AdmissionRegistration(db, TestActor.Admin))).Succeeded);
        var accepted = await service.RespondAsync(issuance.Value, true, identity, AdmissionRegistration(db, identity));
        Assert.True(accepted.Succeeded, accepted.Error);
        Assert.True(await db.Notifications.AnyAsync(x => x.UserId == winner.UserId && x.Title == "League qualification invitation"));
        var membership = await db.LeagueMemberships.SingleAsync(x => x.LeagueTierId == tier.Id);
        Assert.Equal(LeagueAdmissionSource.Qualification, membership.AdmissionSource);
        if (paid)
        {
            Assert.Equal(LeagueMembershipState.PendingAdmission, membership.State);
            Assert.Empty(await db.TournamentRegistrations.ToListAsync());
            var clock = new CheckoutClock(DateTimeOffset.UtcNow);
            var request = await SubmitVerificationFixtureAsync(db, winner, tournament.Id, clock);
            var approval = await Verification(db, TestActor.Admin, clock).DecideAsync(request,
                ManualPaymentDecisionKind.Approve, "Checked independent bank record", Settlement(clock, "qualification-receipt"));
            Assert.True(approval.Succeeded, approval.Error);
            Assert.Equal(ManualPaymentFulfilmentStatus.Registered, approval.Value!.Fulfilment);
        }
        var final = await db.LeagueMemberships.AsNoTracking().SingleAsync(x => x.LeagueTierId == tier.Id);
        Assert.Equal(LeagueMembershipState.Active, final.State);
        Assert.Single(await db.TournamentRegistrations.Where(x => x.TournamentId == tournament.Id).ToListAsync());
    });

    private static LeagueQualificationService Qualification(ApplicationDbContext db) =>
        new(db, new SqlServerLeagueTransaction(db), new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants), TimeProvider.System);

    private static MatchResultProcessor PlayoffProcessor(ApplicationDbContext db) => new(db, new AlphaModeStandingService(db));

    private static Task<AlphaMode.Application.Common.Models.Result<Guid>> CreatePlayoffAsync(LeagueQualificationService service,
        ApplicationDbContext db, QualificationPlayoffRequest input) =>
        service.CreatePlayoffAsync(input, new TournamentService(db, new QualificationOptions(false),
            new SqlServerTournamentRegistrationLock(db), TestActor.Admin), new TournamentStandingsQueryService(db));

    private static async Task<Guid> CaptureQualificationAsync(LeagueQualificationService service, QualificationSeed seed)
    {
        var rule = await service.ConfigureAsync(new(seed.SeasonId, seed.TierId, seed.SourceId, 1, seed.Places, 0));
        Assert.True(rule.Succeeded, rule.Error);
        var command = new QualificationCaptureInput(seed.SeasonId, seed.TierId, 1, Guid.NewGuid());
        var run = await service.CaptureAsync(command);
        Assert.True(run.Succeeded, run.Error);
        Assert.Equal(run.Value, (await service.CaptureAsync(command)).Value);
        return run.Value;
    }

    private static async Task<QualificationSeed> SeedQualificationSourceAsync(ApplicationDbContext db, bool multi, int? entrantCount = null)
    {
        var game = TestData.Game("Qualification scoring fixture");
        var source = TestData.Tournament(game, TournamentStatus.Completed);
        source.Slug = "qualification-scoring-source";
        source.Format = TournamentFormat.League;
        var target = TestData.Tournament(game, TournamentStatus.Draft);
        target.Slug = "qualification-scoring-target";
        target.Format = TournamentFormat.League;
        var season = new LeagueSeason { GameId = game.Id, Code = "PLAYOFF", Name = "Qualification scoring fixture" };
        var tier = NewTier(season.Id, target.Id, 1);
        tier.AdmissionMode = LeagueAdmissionMode.QualificationBased;
        tier.Capacity = tier.QualificationPlaces = multi ? 2 : 1;
        tier.DirectPlaces = 0;
        var players = Enumerable.Range(0, entrantCount ?? (multi ? 4 : 3)).Select(i => TestData.Player($"QualificationCandidate{i}")).ToArray();
        db.AddRange(game, source, target, season, tier);
        db.Players.AddRange(players);
        for (var i = 0; i < players.Length; i++)
        {
            db.TournamentStandings.Add(new() { TournamentId = source.Id, PlayerId = players[i].Id,
                Played = players.Length - 1, Points = multi ? 3 : i < 2 ? 4 : 0, Wins = !multi && i < 2 ? 1 : 0,
                Draws = multi ? 3 : i < 2 ? 1 : 0, Losses = !multi && i == 2 ? 2 : 0,
                ScoreFor = !multi && i < 2 ? 1 : 0, ScoreAgainst = !multi && i == 2 ? 2 : 0 });
            for (var j = i + 1; j < players.Length; j++)
            {
                var match = TestData.Match(game, players[i], players[j], source, MatchStatus.Completed);
                var winner = !multi && j == 2;
                match.WinnerId = winner ? players[i].Id : null;
                match.Score!.PlayerOneScore = winner ? 1 : 0;
                match.Score.PlayerTwoScore = 0;
                db.Matches.Add(match);
            }
        }
        await db.SaveChangesAsync();
        return new(season.Id, tier.Id, source.Id, tier.QualificationPlaces);
    }

    private sealed record QualificationSeed(Guid SeasonId, Guid TierId, Guid SourceId, int Places);
}
