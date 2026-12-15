using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using AlphaMode.Infastructure.Persistence.Configurations;

namespace AlphaMode.Application.Tests.Support;

internal sealed class TestApplicationDbContext : DbContext, IApplicationDbContext
{
    private long _sequence;
    public TestApplicationDbContext(string? databaseName = null) : base(new DbContextOptionsBuilder<TestApplicationDbContext>().UseInMemoryDatabase(databaseName ?? Guid.NewGuid().ToString()).Options) { }
    public DbSet<Player> Players => Set<Player>();
    public DbSet<Game> Games => Set<Game>();
    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<TournamentStage> TournamentStages => Set<TournamentStage>();
    public DbSet<TournamentStageParticipant> TournamentStageParticipants => Set<TournamentStageParticipant>();
    // Fully qualify the entity because the test project's TournamentRegistration namespace
    // would otherwise be selected by the compiler instead of the domain model.
    public DbSet<AlphaMode.Domain.Entities.TournamentRegistration> TournamentRegistrations => Set<AlphaMode.Domain.Entities.TournamentRegistration>();
    public DbSet<QualificationRound> QualificationRounds => Set<QualificationRound>();
    public DbSet<QualificationAssignment> QualificationAssignments => Set<QualificationAssignment>();
    public DbSet<QualificationExclusion> QualificationExclusions => Set<QualificationExclusion>();
    public DbSet<ChampionshipRound> ChampionshipRounds => Set<ChampionshipRound>();
    public DbSet<ChampionshipBracketNode> ChampionshipBracketNodes => Set<ChampionshipBracketNode>();
    public DbSet<ChampionshipExclusion> ChampionshipExclusions => Set<ChampionshipExclusion>();
    public DbSet<Match> Matches => Set<Match>();
    public DbSet<MatchScore> MatchScores => Set<MatchScore>();
    public DbSet<Ranking> Rankings => Set<Ranking>();
    public DbSet<PrizePool> PrizePools => Set<PrizePool>();
    public DbSet<PrizeDistribution> PrizeDistributions => Set<PrizeDistribution>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Notification> Notifications => Set<Notification>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();

    public DbSet<ReceivingBankAccount> ReceivingBankAccounts => Set<ReceivingBankAccount>();
    public DbSet<ReceivingBankAccountRevision> ReceivingBankAccountRevisions => Set<ReceivingBankAccountRevision>();
    public DbSet<ReceivingBankAccountVerification> ReceivingBankAccountVerifications => Set<ReceivingBankAccountVerification>();
    public DbSet<PaymentOperatingEntity> PaymentOperatingEntities => Set<PaymentOperatingEntity>();
    public DbSet<ReceivingAccountOwnershipVerification> ReceivingAccountOwnershipVerifications => Set<ReceivingAccountOwnershipVerification>();
    public DbSet<TournamentManualPaymentSettings> TournamentManualPaymentSettings => Set<TournamentManualPaymentSettings>();
    public DbSet<TournamentEntryHold> TournamentEntryHolds => Set<TournamentEntryHold>();
    public DbSet<ManualPaymentRequest> ManualPaymentRequests => Set<ManualPaymentRequest>();
    public DbSet<ManualTransferSubmission> ManualTransferSubmissions => Set<ManualTransferSubmission>();
    public DbSet<ManualPaymentDecision> ManualPaymentDecisions => Set<ManualPaymentDecision>();
    public DbSet<BankReceiptClaim> BankReceiptClaims => Set<BankReceiptClaim>();
    public DbSet<PilotReceivingAccountFixture> PilotReceivingAccountFixtures => Set<PilotReceivingAccountFixture>();
    public DbSet<ManualPaymentReconciliationCase> ManualPaymentReconciliationCases => Set<ManualPaymentReconciliationCase>();
    public DbSet<ManualPaymentReconciliationEvent> ManualPaymentReconciliationEvents => Set<ManualPaymentReconciliationEvent>();

    public DbSet<LeagueSeason> LeagueSeasons => Set<LeagueSeason>();
    public DbSet<LeagueTier> LeagueTiers => Set<LeagueTier>();
    public DbSet<LeagueMembership> LeagueMemberships => Set<LeagueMembership>();
    public DbSet<QualificationRule> QualificationRules => Set<QualificationRule>();
    public DbSet<LeagueQualificationRun> LeagueQualificationRuns => Set<LeagueQualificationRun>();
    public DbSet<LeagueQualificationCandidate> LeagueQualificationCandidates => Set<LeagueQualificationCandidate>();
    public DbSet<LeagueQualificationDispute> LeagueQualificationDisputes => Set<LeagueQualificationDispute>();
    public DbSet<LeagueQualificationDisputePlayer> LeagueQualificationDisputePlayers => Set<LeagueQualificationDisputePlayer>();
    public DbSet<LeagueQualificationPlayoffRound> LeagueQualificationPlayoffRounds => Set<LeagueQualificationPlayoffRound>();
    public DbSet<LeagueQualificationPlayoffEntrant> LeagueQualificationPlayoffEntrants => Set<LeagueQualificationPlayoffEntrant>();
    public DbSet<LeagueTransferRequest> LeagueTransferRequests => Set<LeagueTransferRequest>();
    public DbSet<LeagueTransferLeg> LeagueTransferLegs => Set<LeagueTransferLeg>();
    public DbSet<LeagueSeatReservation> LeagueSeatReservations => Set<LeagueSeatReservation>();
    public DbSet<PaidLeagueTransferTerms> PaidLeagueTransferTerms => Set<PaidLeagueTransferTerms>();
    public DbSet<LeagueQualificationVacancyRecovery> LeagueQualificationVacancyRecoveries => Set<LeagueQualificationVacancyRecovery>();
    public DbSet<TournamentInvitation> TournamentInvitations => Set<TournamentInvitation>();
    public DbSet<MembershipTransferHistory> MembershipTransferHistory => Set<MembershipTransferHistory>();
    public DbSet<LeagueUnderfilledApproval> LeagueUnderfilledApprovals => Set<LeagueUnderfilledApproval>();
    public DbSet<LeagueNotificationOutbox> LeagueNotificationOutbox => Set<LeagueNotificationOutbox>();
    public DbSet<TournamentStanding> TournamentStandings => Set<TournamentStanding>();
    public DbSet<FootballRatingHistory> FootballRatingHistories => Set<FootballRatingHistory>();
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<PilotReceivingAccountFixture>().HasKey(x => x.ReceivingBankAccountRevisionId);
        modelBuilder.ApplyConfiguration(new LeagueQualificationPlayoffEntrantConfiguration());
        modelBuilder.ApplyConfiguration(new TournamentStageConfiguration());
        modelBuilder.ApplyConfiguration(new ChampionshipRoundConfiguration());
        modelBuilder.ApplyConfiguration(new ChampionshipBracketNodeConfiguration());
        modelBuilder.ApplyConfiguration(new ChampionshipExclusionConfiguration());
        modelBuilder.ApplyConfiguration(new TournamentStageParticipantConfiguration());
        modelBuilder.ApplyConfigurationsFromAssembly(typeof(QualificationRoundConfiguration).Assembly,
            type => type == typeof(QualificationRoundConfiguration));
    }

    public Task<long> GetNextFootballRatingSequenceAsync(CancellationToken cancellationToken = default) => Task.FromResult(Interlocked.Increment(ref _sequence));
}
