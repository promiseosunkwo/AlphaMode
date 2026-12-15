using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using RegistrationEntity = AlphaMode.Domain.Entities.TournamentRegistration;
namespace AlphaMode.Application.Common.Interfaces;

public interface IApplicationDbContext
{
    DbSet<Player> Players { get; }

    DbSet<Game> Games { get; }

    DbSet<Tournament> Tournaments { get; }
    DbSet<TournamentStage> TournamentStages { get; }
    DbSet<TournamentStageParticipant> TournamentStageParticipants { get; }

    DbSet<RegistrationEntity> TournamentRegistrations { get; }

    DbSet<QualificationRound> QualificationRounds { get; }
    DbSet<QualificationAssignment> QualificationAssignments { get; }
    DbSet<QualificationExclusion> QualificationExclusions { get; }
    DbSet<ChampionshipRound> ChampionshipRounds { get; }
    DbSet<ChampionshipBracketNode> ChampionshipBracketNodes { get; }
    DbSet<ChampionshipExclusion> ChampionshipExclusions { get; }
    DbSet<Match> Matches { get; }

    DbSet<MatchScore> MatchScores { get; }

    DbSet<Ranking> Rankings { get; }

    DbSet<PrizePool> PrizePools { get; }

    DbSet<PrizeDistribution> PrizeDistributions { get; }

    DbSet<Payment> Payments { get; }

    DbSet<Notification> Notifications { get; }
    IQueryable<AlphaMode.Application.Notifications.DTOs.BroadcastNotificationRow> BroadcastNotificationRows() =>
        Notifications.AsNoTracking().Select(x => new AlphaMode.Application.Notifications.DTOs.BroadcastNotificationRow
        {
            Title = x.Title, Message = x.Message, TitleLength = x.Title.Length, MessageLength = x.Message.Length,
            CreatedDate = x.CreatedDate, IsRead = x.IsRead
        });

    DbSet<AuditLog> AuditLogs { get; }

    DbSet<ReceivingBankAccount> ReceivingBankAccounts { get; }
    DbSet<ReceivingBankAccountRevision> ReceivingBankAccountRevisions { get; }
    DbSet<ReceivingBankAccountVerification> ReceivingBankAccountVerifications { get; }
    DbSet<PaymentOperatingEntity> PaymentOperatingEntities { get; }
    DbSet<ReceivingAccountOwnershipVerification> ReceivingAccountOwnershipVerifications { get; }
    DbSet<TournamentManualPaymentSettings> TournamentManualPaymentSettings { get; }
    DbSet<TournamentEntryHold> TournamentEntryHolds { get; }
    DbSet<ManualPaymentRequest> ManualPaymentRequests { get; }
    DbSet<ManualTransferSubmission> ManualTransferSubmissions { get; }
    DbSet<ManualPaymentDecision> ManualPaymentDecisions { get; }
    DbSet<BankReceiptClaim> BankReceiptClaims { get; }
    DbSet<PilotReceivingAccountFixture> PilotReceivingAccountFixtures { get; }
    DbSet<ManualPaymentReconciliationCase> ManualPaymentReconciliationCases { get; }
    DbSet<ManualPaymentReconciliationEvent> ManualPaymentReconciliationEvents { get; }

    DbSet<LeagueSeason> LeagueSeasons { get; }
    DbSet<LeagueTier> LeagueTiers { get; }
    DbSet<LeagueMembership> LeagueMemberships { get; }
    DbSet<QualificationRule> QualificationRules { get; }
    DbSet<LeagueQualificationRun> LeagueQualificationRuns { get; }
    DbSet<LeagueQualificationCandidate> LeagueQualificationCandidates { get; }
    DbSet<LeagueQualificationDispute> LeagueQualificationDisputes { get; }
    DbSet<LeagueQualificationDisputePlayer> LeagueQualificationDisputePlayers { get; }
    DbSet<LeagueQualificationPlayoffRound> LeagueQualificationPlayoffRounds { get; }
    DbSet<LeagueQualificationPlayoffEntrant> LeagueQualificationPlayoffEntrants { get; }
    DbSet<LeagueTransferRequest> LeagueTransferRequests { get; }
    DbSet<LeagueTransferLeg> LeagueTransferLegs { get; }
    DbSet<LeagueSeatReservation> LeagueSeatReservations { get; }
    DbSet<PaidLeagueTransferTerms> PaidLeagueTransferTerms { get; }
    DbSet<LeagueQualificationVacancyRecovery> LeagueQualificationVacancyRecoveries { get; }
    DbSet<TournamentInvitation> TournamentInvitations { get; }
    DbSet<MembershipTransferHistory> MembershipTransferHistory { get; }
    DbSet<LeagueUnderfilledApproval> LeagueUnderfilledApprovals { get; }
    DbSet<LeagueNotificationOutbox> LeagueNotificationOutbox { get; }

    DbSet<TournamentStanding> TournamentStandings { get;}

    DbSet<FootballRatingHistory> FootballRatingHistories { get; }

    // Elo history needs one database-generated order value per match so concurrent result
    // submissions cannot receive the same replay position.
    Task<long> GetNextFootballRatingSequenceAsync(CancellationToken cancellationToken = default);

    bool HasRatingLock(Guid gameId) => false;
    void AdvanceChampionshipVersion(ChampionshipBracketNode node) =>
        throw new NotSupportedException("Championship version updates require a relational persistence context.");

    Task<int> SaveChangesAsync(CancellationToken cancellationToken = default);
}

