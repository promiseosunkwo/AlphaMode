using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class LeagueSeasonConfiguration : IEntityTypeConfiguration<LeagueSeason>
{
    public void Configure(EntityTypeBuilder<LeagueSeason> b)
    {
        b.ToTable("LeagueSeasons", table => table.HasCheckConstraint("CK_LeagueSeasons_State", "[State] BETWEEN 0 AND 2"));
        b.HasOne<Game>().WithMany().HasForeignKey(x => x.GameId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.Code).HasMaxLength(40).IsRequired();
        b.Property(x => x.Name).HasMaxLength(150).IsRequired();
        b.HasIndex(x => new { x.GameId, x.Code }).IsUnique();
    }
}

public sealed class LeagueTierConfiguration : IEntityTypeConfiguration<LeagueTier>
{
    public void Configure(EntityTypeBuilder<LeagueTier> b)
    {
        b.ToTable("LeagueTiers", table =>
        {
            table.HasCheckConstraint("CK_LeagueTiers_Limits",
                "[Ordinal] > 0 AND [Capacity] > 0 AND [DirectPlaces] >= 0 AND [QualificationPlaces] >= 0 AND CAST([DirectPlaces] AS bigint) + [QualificationPlaces] <= [Capacity]");
            table.HasCheckConstraint("CK_LeagueTiers_Mode",
                "[AdmissionMode] BETWEEN 0 AND 3");
            table.HasCheckConstraint("CK_LeagueTiers_InvitationHours",
                "[InitialInvitationHours] > 0 AND [ReplacementInvitationHours] > 0 AND [ReplacementCutoffHours] >= 0");
            table.HasCheckConstraint("CK_LeagueTiers_RosterRevision",
                "[RosterRevision] >= 0 AND ([ReconciledRosterRevision] IS NULL OR [ReconciledRosterRevision] BETWEEN 0 AND [RosterRevision])");
        });
        b.HasAlternateKey(x => new { x.LeagueSeasonId, x.Id });
        b.HasOne<LeagueSeason>().WithMany().HasForeignKey(x => x.LeagueSeasonId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.TournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueSeasonId, x.Ordinal }).IsUnique();
        b.HasIndex(x => x.TournamentId).IsUnique();
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueMembershipConfiguration : IEntityTypeConfiguration<LeagueMembership>
{
    public void Configure(EntityTypeBuilder<LeagueMembership> b)
    {
        b.ToTable("LeagueMemberships", table =>
        {
            table.HasCheckConstraint("CK_LeagueMemberships_State",
                "[State] BETWEEN 0 AND 2 AND (([State] = 2 AND [EndedAtUtc] IS NOT NULL) OR ([State] <> 2 AND [EndedAtUtc] IS NULL)) AND ([State] <> 1 OR [TournamentRegistrationId] IS NOT NULL)");
            table.HasCheckConstraint("CK_LeagueMemberships_Dates",
                "[EndedAtUtc] IS NULL OR [EndedAtUtc] >= [EffectiveFromUtc]");
        });
        b.HasAlternateKey(x => new { x.LeagueSeasonId, x.PlayerId, x.Id });
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.LeagueTierId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<TournamentRegistration>().WithMany().HasForeignKey(x => x.TournamentRegistrationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueSeasonId, x.PlayerId }).IsUnique().HasFilter("[State] IN (0, 1)");
        b.HasIndex(x => x.TournamentRegistrationId).IsUnique().HasFilter("[TournamentRegistrationId] IS NOT NULL");
        b.HasIndex(x => new { x.LeagueTierId, x.State });
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class QualificationRuleConfiguration : IEntityTypeConfiguration<QualificationRule>
{
    public void Configure(EntityTypeBuilder<QualificationRule> b)
    {
        b.ToTable("QualificationRules", table =>
        {
            table.HasCheckConstraint("CK_QualificationRules_Ranks",
                "[FirstRank] > 0 AND [LastRank] >= [FirstRank] AND [Revision] > 0");
        });
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.LeagueTierId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.SourceTournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueTierId, x.Revision }).IsUnique();
    }
}

public sealed class LeagueQualificationRunConfiguration : IEntityTypeConfiguration<LeagueQualificationRun>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationRun> b)
    {
        b.ToTable("LeagueQualificationRuns", table =>
        {
            table.HasCheckConstraint("CK_LeagueQualificationRuns_Dates",
                "[CapturedAtUtc] >= [SourceFinalizedAtUtc]");
            table.HasCheckConstraint("CK_LeagueQualificationRuns_Revision",
                "[RunRevision] > 0 AND (([IsCurrent] = 1 AND [State] IN (0, 1)) OR ([IsCurrent] = 0 AND [State] = 2))");
            table.HasCheckConstraint("CK_LeagueQualificationRuns_Fingerprint",
                "([State] <> 1 AND [FingerprintVersion] = 0 AND [SourceFingerprint] IS NULL) OR " +
                "([FingerprintVersion] > 0 AND [SourceFingerprint] IS NOT NULL AND LEN([SourceFingerprint]) = 64)");
        });
        b.HasOne<QualificationRule>().WithMany().HasForeignKey(x => x.QualificationRuleId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.OperationId).IsUnique();
        b.HasIndex(x => new { x.QualificationRuleId, x.RunRevision }).IsUnique();
        b.HasIndex(x => x.QualificationRuleId).IsUnique().HasFilter("[IsCurrent] = 1");
        b.Property(x => x.SourceFingerprint).HasMaxLength(64).IsUnicode(false);
        b.Property(x => x.RunRevision).HasDefaultValue(1);
        b.Property(x => x.IsCurrent).HasDefaultValue(true);
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueQualificationCandidateConfiguration : IEntityTypeConfiguration<LeagueQualificationCandidate>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationCandidate> b)
    {
        b.ToTable("LeagueQualificationCandidates", table =>
        {
            table.HasCheckConstraint("CK_LeagueQualificationCandidates_Rank",
                "[Rank] > 0 AND [Sequence] > 0");
        });
        b.HasOne<LeagueQualificationRun>().WithMany().HasForeignKey(x => x.LeagueQualificationRunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueQualificationRunId, x.PlayerId }).IsUnique();
        b.HasIndex(x => new { x.LeagueQualificationRunId, x.Sequence }).IsUnique();
    }
}

public sealed class LeagueTransferRequestConfiguration : IEntityTypeConfiguration<LeagueTransferRequest>
{
    public void Configure(EntityTypeBuilder<LeagueTransferRequest> b)
    {
        b.ToTable("LeagueTransferRequests", table =>
        {
            table.HasCheckConstraint("CK_LeagueTransferRequests_Reason",
                "LEN(LTRIM(RTRIM([Reason]))) > 0");
            table.HasCheckConstraint("CK_LeagueTransferRequests_State",
                "[State] BETWEEN 0 AND 3 AND (([State] = 0 AND [ResolvedAtUtc] IS NULL) OR ([State] <> 0 AND [ResolvedAtUtc] IS NOT NULL))");
            table.HasCheckConstraint("CK_LeagueTransferRequests_Dates",
                "[ResolvedAtUtc] IS NULL OR [ResolvedAtUtc] >= [CreatedAtUtc]");
        });
        b.HasAlternateKey(x => new { x.LeagueSeasonId, x.Id });
        b.HasOne<LeagueSeason>().WithMany().HasForeignKey(x => x.LeagueSeasonId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.OperationId).IsUnique();
        b.Property(x => x.AdministratorId).HasMaxLength(450).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueTransferLegConfiguration : IEntityTypeConfiguration<LeagueTransferLeg>
{
    public void Configure(EntityTypeBuilder<LeagueTransferLeg> b)
    {
        b.ToTable("LeagueTransferLegs", table =>
        {
            table.HasCheckConstraint("CK_LeagueTransferLegs_Tiers",
                "[SourceTierId] <> [DestinationTierId]");
        });
        b.HasAlternateKey(x => new { x.LeagueSeasonId, x.PlayerId, x.DestinationTierId, x.Id });
        b.HasOne<LeagueTransferRequest>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.LeagueTransferRequestId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueMembership>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, x.PlayerId, Id = x.SourceMembershipId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.PlayerId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.SourceTierId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.DestinationTierId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.SourceMembershipId).IsUnique().HasFilter("[IsOpen] = 1");
        b.HasIndex(x => new { x.LeagueTransferRequestId, x.PlayerId }).IsUnique();
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueSeatReservationConfiguration : IEntityTypeConfiguration<LeagueSeatReservation>
{
    public void Configure(EntityTypeBuilder<LeagueSeatReservation> b)
    {
        b.ToTable("LeagueSeatReservations", table =>
        {
            table.HasCheckConstraint("CK_LeagueSeatReservations_Dates",
                "[ExpiresAtUtc] > [ReservedAtUtc] AND ([ReleasedAtUtc] IS NULL OR [ReleasedAtUtc] >= [ReservedAtUtc])");
            table.HasCheckConstraint("CK_LeagueSeatReservations_QualificationSource",
                "([QualificationCandidateId] IS NOT NULL AND [AdmissionSource] = 1) OR ([QualificationCandidateId] IS NULL AND [AdmissionSource] <> 1)");
            table.HasCheckConstraint("CK_LeagueSeatReservations_Source",
                "([TransferLegId] IS NOT NULL AND [AdmissionSource] = 3) OR ([TransferLegId] IS NULL AND [AdmissionSource] BETWEEN 0 AND 2)");
        });
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => new { x.LeagueSeasonId, Id = x.LeagueTierId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueTransferLeg>().WithMany()
            .HasForeignKey(x => new { x.LeagueSeasonId, x.PlayerId, DestinationTierId = x.LeagueTierId, Id = x.TransferLegId })
            .HasPrincipalKey(x => new { x.LeagueSeasonId, x.PlayerId, x.DestinationTierId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueSeasonId, x.PlayerId }).IsUnique()
            .HasFilter("[ReleasedAtUtc] IS NULL AND [TransferLegId] IS NULL");
        b.HasOne<LeagueQualificationCandidate>().WithMany().HasForeignKey(x => x.QualificationCandidateId)
            .OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.QualificationCandidateId).IsUnique()
            .HasFilter("[ReleasedAtUtc] IS NULL AND [QualificationCandidateId] IS NOT NULL");
        b.HasIndex(x => x.TransferLegId).IsUnique().HasFilter("[ReleasedAtUtc] IS NULL AND [TransferLegId] IS NOT NULL");
        b.HasIndex(x => new { x.LeagueTierId, x.ReleasedAtUtc, x.ExpiresAtUtc });
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class TournamentInvitationConfiguration : IEntityTypeConfiguration<TournamentInvitation>
{
    public void Configure(EntityTypeBuilder<TournamentInvitation> b)
    {
        b.ToTable("TournamentInvitations", table =>
        {
            table.HasCheckConstraint("CK_TournamentInvitations_Dates",
                "[DeadlineAtUtc] > [IssuedAtUtc] AND ([RespondedAtUtc] IS NULL OR [RespondedAtUtc] >= [IssuedAtUtc])");
            table.HasCheckConstraint("CK_TournamentInvitations_State",
                "[State] BETWEEN 0 AND 4 AND (([State] = 0 AND [RespondedAtUtc] IS NULL) OR ([State] <> 0 AND [RespondedAtUtc] IS NOT NULL))");
        });
        b.HasOne<LeagueSeatReservation>().WithMany().HasForeignKey(x => x.LeagueSeatReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueSeatReservation>().WithMany().HasForeignKey(x => x.ReplacesReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueMembership>().WithMany().HasForeignKey(x => x.PaidSourceMembershipId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.ReplacesReservationId).IsUnique().HasFilter("[ReplacesReservationId] IS NOT NULL");
        b.HasIndex(x => x.OperationId).IsUnique();
        b.HasIndex(x => x.LeagueSeatReservationId).IsUnique().HasFilter("[State] = 0");
        b.HasIndex(x => new { x.State, x.DeadlineAtUtc });
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class MembershipTransferHistoryConfiguration : IEntityTypeConfiguration<MembershipTransferHistory>
{
    public void Configure(EntityTypeBuilder<MembershipTransferHistory> b)
    {
        b.ToTable("MembershipTransferHistory", table =>
        {
            table.HasCheckConstraint("CK_MembershipTransferHistory_Reason",
                "LEN(LTRIM(RTRIM([Reason]))) > 0");
        });
        b.HasOne<LeagueTransferLeg>().WithMany().HasForeignKey(x => x.LeagueTransferLegId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.LeagueTransferLegId).IsUnique();
        b.Property(x => x.AdministratorId).HasMaxLength(450).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
    }
}

public sealed class LeagueUnderfilledApprovalConfiguration : IEntityTypeConfiguration<LeagueUnderfilledApproval>
{
    public void Configure(EntityTypeBuilder<LeagueUnderfilledApproval> b)
    {
        b.ToTable("LeagueUnderfilledApprovals", table =>
        {
            table.HasCheckConstraint("CK_LeagueUnderfilledApprovals_Revision",
                "[RosterRevision] >= 0 AND [EntrantCount] >= 0");
            table.HasCheckConstraint("CK_LeagueUnderfilledApprovals_Reason",
                "LEN(LTRIM(RTRIM([Reason]))) > 0");
        });
        b.HasOne<LeagueTier>().WithMany().HasForeignKey(x => x.LeagueTierId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueTierId, x.RosterRevision }).IsUnique();
        b.Property(x => x.AdministratorId).HasMaxLength(450).IsRequired();
        b.Property(x => x.Reason).HasMaxLength(500).IsRequired();
    }
}

public sealed class LeagueNotificationOutboxConfiguration : IEntityTypeConfiguration<LeagueNotificationOutbox>
{
    public void Configure(EntityTypeBuilder<LeagueNotificationOutbox> b)
    {
        b.ToTable("LeagueNotificationOutbox");
        b.HasOne<ApplicationUser>().WithMany().HasForeignKey(x => x.RecipientUserId).OnDelete(DeleteBehavior.Restrict);
        b.Property(x => x.RecipientUserId).HasMaxLength(450).IsRequired();
        b.Property(x => x.NotificationKind).HasMaxLength(80).IsRequired();
        b.Property(x => x.Title).HasMaxLength(150).IsRequired();
        b.Property(x => x.Message).HasMaxLength(1000).IsRequired();
        b.HasIndex(x => new { x.EventId, x.RecipientUserId, x.NotificationKind }).IsUnique();
        b.HasIndex(x => x.CreatedAtUtc).HasFilter("[DeliveredAtUtc] IS NULL");
    }
}
