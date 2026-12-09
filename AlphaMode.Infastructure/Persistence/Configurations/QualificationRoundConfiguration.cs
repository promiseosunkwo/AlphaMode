using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class QualificationRoundConfiguration : IEntityTypeConfiguration<QualificationRound>,
    IEntityTypeConfiguration<QualificationAssignment>, IEntityTypeConfiguration<QualificationExclusion>
{
    public void Configure(EntityTypeBuilder<QualificationRound> builder)
    {
        builder.ToTable("QualificationRounds", table => table.HasCheckConstraint("CK_QualificationRounds_Number", "[Number] > 0"));
        builder.HasAlternateKey(x => new { x.TournamentId, x.StageId, x.Id });
        builder.HasAlternateKey(x => new { x.StageId, x.Id });
        builder.HasIndex(x => new { x.StageId, x.Number }).IsUnique();
        builder.HasOne(x => x.Stage).WithMany().HasForeignKey(x => new { x.TournamentId, x.StageId })
            .HasPrincipalKey(x => new { x.TournamentId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.PreparedBy).HasMaxLength(450);
        builder.Property(x => x.PublishedBy).HasMaxLength(450);
    }

    public void Configure(EntityTypeBuilder<QualificationAssignment> builder)
    {
        builder.ToTable("QualificationAssignments", table => table.HasCheckConstraint("CK_QualificationAssignments_Side",
            "[Position] > 0 AND (([MatchId] IS NULL AND [MatchSide] IS NULL) OR ([MatchId] IS NOT NULL AND [MatchSide] IS NOT NULL AND [MatchSide] IN (1,2)))"));
        builder.HasKey(x => new { x.RoundId, x.RegistrationId });
        builder.HasOne(x => x.Match).WithMany().HasForeignKey(x => x.MatchId).OnDelete(DeleteBehavior.Restrict);
        builder.HasAlternateKey(x => new { x.StageId, x.RoundId, x.RegistrationId });
        builder.HasIndex(x => new { x.RoundId, x.Position }).IsUnique();
        builder.HasIndex(x => new { x.MatchId, x.MatchSide }).IsUnique().HasFilter("[MatchId] IS NOT NULL");
        builder.HasOne(x => x.Round).WithMany(x => x.Assignments).HasForeignKey(x => new { x.StageId, x.RoundId })
            .HasPrincipalKey(x => new { x.StageId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.Participant).WithMany().HasForeignKey(x => new { x.StageId, x.RegistrationId })
            .OnDelete(DeleteBehavior.Restrict);
    }

    public void Configure(EntityTypeBuilder<QualificationExclusion> builder)
    {
        builder.HasKey(x => new { x.StageId, x.RegistrationId });
        builder.HasOne(x => x.Participant).WithMany().HasForeignKey(x => new { x.StageId, x.RegistrationId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.Property(x => x.Reason).HasMaxLength(500);
        builder.Property(x => x.RecordedBy).HasMaxLength(450);
    }
}