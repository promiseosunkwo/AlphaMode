using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class LeagueQualificationDisputeConfiguration : IEntityTypeConfiguration<LeagueQualificationDispute>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationDispute> b)
    {
        b.ToTable("LeagueQualificationDisputes", table =>
        {
            table.HasCheckConstraint("CK_LeagueQualificationDisputes_Positions",
                "[FirstAffectedRank] > 0 AND [LastAffectedRank] > [FirstAffectedRank] AND [PlacesAvailable] > 0 " +
                "AND [PlacesAvailable] <= CAST([LastAffectedRank] AS bigint) - [FirstAffectedRank]");
            table.HasCheckConstraint("CK_LeagueQualificationDisputes_Scope",
                "([ParentRoundId] IS NULL OR [VacancyReservationId] IS NULL) AND " +
                "([FirstAwardRank] IS NULL OR ([FirstAwardRank] > 0 AND ([ParentRoundId] IS NOT NULL OR ([FirstAwardRank] >= [FirstAffectedRank] AND CAST([FirstAwardRank] AS bigint) + [PlacesAvailable] - 1 <= [LastAffectedRank]))))");
            table.HasCheckConstraint("CK_LeagueQualificationDisputes_Dates",
                "[ResolvedAtUtc] IS NULL OR [ResolvedAtUtc] >= [CreatedAtUtc]");
        });
        b.HasOne<LeagueQualificationRun>().WithMany().HasForeignKey(x => x.LeagueQualificationRunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueQualificationPlayoffRound>().WithMany().HasForeignKey(x => x.ParentRoundId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueSeatReservation>().WithMany().HasForeignKey(x => x.VacancyReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.LeagueQualificationRunId, x.FirstAffectedRank, x.LastAffectedRank }).IsUnique()
            .HasFilter("[ParentRoundId] IS NULL AND [VacancyReservationId] IS NULL");
        b.HasIndex(x => new { x.ParentRoundId, x.FirstAffectedRank, x.LastAffectedRank }).IsUnique().HasFilter("[ParentRoundId] IS NOT NULL");
        b.HasIndex(x => x.VacancyReservationId).IsUnique().HasFilter("[VacancyReservationId] IS NOT NULL AND [SupersededAtUtc] IS NULL");
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueQualificationPlayoffRoundConfiguration : IEntityTypeConfiguration<LeagueQualificationPlayoffRound>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationPlayoffRound> b)
    {
        b.ToTable("LeagueQualificationPlayoffRounds", table =>
        {
            table.HasCheckConstraint("CK_LeagueQualificationPlayoffRounds_Format",
                $"[Sequence] > 0 AND [FirstAwardRank] > 0 AND [PlacesAvailable] > 0 AND ([Format] = {(int)TournamentFormat.League} " +
                $"OR ([Format] = {(int)TournamentFormat.SingleElimination} AND [PlacesAvailable] = 1))");
            table.HasCheckConstraint("CK_LeagueQualificationPlayoffRounds_Finalized",
                "([FinalizedAtUtc] IS NULL AND [ResultFingerprint] IS NULL) OR " +
                "([FinalizedAtUtc] IS NOT NULL AND [FinalizedAtUtc] >= [CreatedAtUtc] AND [ResultFingerprint] IS NOT NULL AND LEN([ResultFingerprint]) = 64)");
        });
        b.HasOne<LeagueQualificationDispute>().WithMany().HasForeignKey(x => x.DisputeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Tournament>().WithMany().HasForeignKey(x => x.TournamentId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DisputeId, x.Sequence }).IsUnique();
        b.HasIndex(x => x.DisputeId).IsUnique().HasFilter("[FinalizedAtUtc] IS NULL");
        b.HasIndex(x => x.TournamentId).IsUnique();
        b.HasIndex(x => x.OperationId).IsUnique();
        b.Property(x => x.ResultFingerprint).HasMaxLength(64).IsUnicode(false);
        b.Property(x => x.Version).IsRowVersion();
    }
}

public sealed class LeagueQualificationPlayoffEntrantConfiguration : IEntityTypeConfiguration<LeagueQualificationPlayoffEntrant>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationPlayoffEntrant> b)
    {
        b.ToTable("LeagueQualificationPlayoffEntrants", table =>
            table.HasCheckConstraint("CK_LeagueQualificationPlayoffEntrants_Ranks",
                "([PlayoffRank] IS NULL OR [PlayoffRank] > 0) AND " +
                "([AwardedQualificationRank] IS NULL OR ([AwardedQualificationRank] > 0 AND [PlayoffRank] IS NOT NULL))"));
        b.ToTable("LeagueQualificationPlayoffEntrants", table =>
            table.HasCheckConstraint("CK_LeagueQualificationPlayoffEntrants_SharedRank",
                "[QualifiedAtRank] IS NULL OR ([QualifiedAtRank] > 0 AND [PlayoffRank] IS NOT NULL AND [AwardedQualificationRank] IS NULL)"));
        b.HasKey(x => new { x.PlayoffRoundId, x.PlayerId });
        b.HasOne<LeagueQualificationPlayoffRound>().WithMany().HasForeignKey(x => x.PlayoffRoundId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.PlayoffRoundId, x.AwardedQualificationRank }).IsUnique().HasFilter("[AwardedQualificationRank] IS NOT NULL");
    }
}

public sealed class LeagueQualificationDisputePlayerConfiguration : IEntityTypeConfiguration<LeagueQualificationDisputePlayer>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationDisputePlayer> b)
    {
        b.HasOne<LeagueQualificationDispute>().WithMany().HasForeignKey(x => x.DisputeId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<Player>().WithMany().HasForeignKey(x => x.PlayerId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => new { x.DisputeId, x.PlayerId }).IsUnique();
    }
}
public sealed class LeagueQualificationVacancyRecoveryConfiguration : IEntityTypeConfiguration<LeagueQualificationVacancyRecovery>
{
    public void Configure(EntityTypeBuilder<LeagueQualificationVacancyRecovery> b)
    {
        b.ToTable("LeagueQualificationVacancyRecoveries");
        b.HasOne<LeagueSeatReservation>().WithMany().HasForeignKey(x => x.ReservationId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueQualificationRun>().WithMany().HasForeignKey(x => x.ReviewedRunId).OnDelete(DeleteBehavior.Restrict);
        b.HasOne<LeagueQualificationDispute>().WithMany().HasForeignKey(x => x.SupersededDisputeId).OnDelete(DeleteBehavior.Restrict);
        b.HasIndex(x => x.OperationId).IsUnique();
        b.HasIndex(x => new { x.ReservationId, x.RecordedAtUtc, x.Id });
        b.Property(x => x.AdministratorId).HasMaxLength(450);
        b.Property(x => x.Reason).HasMaxLength(500);
        b.Property(x => x.SourceFingerprint).HasMaxLength(64).IsUnicode(false);
    }
}