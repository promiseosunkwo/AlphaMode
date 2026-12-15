using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Common;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Infrastructure.Persistence;

public class ApplicationDbContext : IdentityDbContext<ApplicationUser>, IApplicationDbContext
{
    public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options) : base(options)
    {
    }

    internal bool OwnsCoordinatedResultTransaction { get; set; }
    internal Guid? LockedRatingGame { get; set; }
    public bool HasRatingLock(Guid gameId) => LockedRatingGame == gameId && Database.CurrentTransaction is not null;
    public void AdvanceChampionshipVersion(ChampionshipBracketNode node) => Entry(node).Property(x => x.Position).IsModified = true;

    #region DbSets

    public DbSet<Player> Players => Set<Player>();

    public DbSet<Game> Games => Set<Game>();

    public DbSet<Tournament> Tournaments => Set<Tournament>();
    public DbSet<TournamentStage> TournamentStages => Set<TournamentStage>();
    public DbSet<TournamentStageParticipant> TournamentStageParticipants => Set<TournamentStageParticipant>();

    public DbSet<TournamentRegistration> TournamentRegistrations => Set<TournamentRegistration>();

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

    public DbSet<Payment> Payments => Set<Payment>();

    public DbSet<Notification> Notifications => Set<Notification>();

    // Match the original ordinal grouping, including case and trailing spaces under SQL Server collation.
    public IQueryable<AlphaMode.Application.Notifications.DTOs.BroadcastNotificationRow> BroadcastNotificationRows() =>
        Notifications.AsNoTracking().Select(x => new AlphaMode.Application.Notifications.DTOs.BroadcastNotificationRow
        {
            Title = EF.Functions.Collate(x.Title, "Latin1_General_100_BIN2"),
            Message = EF.Functions.Collate(x.Message, "Latin1_General_100_BIN2"),
            TitleLength = EF.Functions.DataLength(x.Title) ?? 0,
            MessageLength = EF.Functions.DataLength(x.Message) ?? 0,
            CreatedDate = x.CreatedDate,
            IsRead = x.IsRead
        });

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
    public DbSet<ManualPaymentReconciliationCase> ManualPaymentReconciliationCases => Set<ManualPaymentReconciliationCase>();
    public DbSet<ManualPaymentReconciliationEvent> ManualPaymentReconciliationEvents => Set<ManualPaymentReconciliationEvent>();
    public DbSet<BankReceiptClaim> BankReceiptClaims => Set<BankReceiptClaim>();
    public DbSet<PilotReceivingAccountFixture> PilotReceivingAccountFixtures => Set<PilotReceivingAccountFixture>();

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

    public DbSet<PrizeDistribution> PrizeDistributions => Set<PrizeDistribution>();

    public DbSet<TournamentStanding> TournamentStandings => Set<TournamentStanding>();

    public DbSet<FootballRatingHistory> FootballRatingHistories => Set<FootballRatingHistory>();


    #endregion

    public async Task<long> GetNextFootballRatingSequenceAsync(CancellationToken cancellationToken = default)
    {
        // SQL Server owns sequence generation, avoiding the race condition caused by Max + 1.
        // Materialize first because SQL Server disallows NEXT VALUE FOR in a derived table.
        var values = await Database.SqlQueryRaw<long>(
                "SELECT NEXT VALUE FOR dbo.FootballRatingSequence AS [Value]")
            .ToListAsync(cancellationToken);
        return values.Single();
    }

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.ApplyConfigurationsFromAssembly(
            typeof(ApplicationDbContext).Assembly); // applies configration from my custom configuration classes in infastructure/persistence/configurations folder
    }


    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        ProtectReconciliationHistory();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        ProtectReconciliationHistory();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    private void ProtectReconciliationHistory()
    {
        if (ChangeTracker.Entries<ManualPaymentReconciliationEvent>()
            .Any(x => x.State is EntityState.Modified or EntityState.Deleted))
            throw new InvalidOperationException("Reconciliation history is append-only.");
    }

    public override async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        var entries = ChangeTracker.Entries().Where(e =>
                e.Entity is AuditableEntity &&
                (e.State == EntityState.Added ||
                 e.State == EntityState.Modified));

        foreach (var entry in entries)
        {
            var entity = (AuditableEntity)entry.Entity;

            if (entry.State == EntityState.Added)
            {
                entity.CreatedDate = DateTime.UtcNow;
            }

            entity.ModifiedDate = DateTime.UtcNow;
        }

        return await base.SaveChangesAsync(cancellationToken);
    }
}

