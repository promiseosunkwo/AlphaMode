using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class TournamentStageParticipantConfiguration : IEntityTypeConfiguration<TournamentStageParticipant>
{
    public void Configure(EntityTypeBuilder<TournamentStageParticipant> builder)
    {
        builder.ToTable("TournamentStageParticipants", table =>
            table.HasCheckConstraint("CK_TournamentStageParticipants_ChampionshipSeed",
                "[ChampionshipSeed] IS NULL OR ([ChampionshipSeed] BETWEEN 1 AND 128 AND [QualifiedFromStageId] IS NOT NULL)"));
        builder.HasIndex(x => new { x.StageId, x.ChampionshipSeed }).IsUnique()
            .HasFilter("[ChampionshipSeed] IS NOT NULL");
        builder.HasKey(participant => new { participant.StageId, participant.RegistrationId });
        builder.HasAlternateKey(x => new { x.TournamentId, x.StageId, x.RegistrationId });
        builder.HasIndex(x => new { x.TournamentId, x.StageId });
        builder.HasOne(x => x.QualifiedFrom).WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.QualifiedFromStageId, x.RegistrationId })
            .HasPrincipalKey(x => new { x.TournamentId, x.StageId, x.RegistrationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(x => x.QualifiedInAssignment).WithMany()
            .HasForeignKey(x => new { x.QualifiedFromStageId, x.QualifiedInRoundId, x.RegistrationId })
            .HasPrincipalKey(x => new { x.StageId, x.RoundId, x.RegistrationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(participant => participant.Stage).WithMany(stage => stage.Participants)
            .HasForeignKey(participant => new { participant.TournamentId, participant.StageId })
            .HasPrincipalKey(stage => new { stage.TournamentId, stage.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne(participant => participant.Registration).WithMany()
            .HasForeignKey(participant => new { participant.TournamentId, participant.RegistrationId })
            .HasPrincipalKey(registration => new { registration.TournamentId, registration.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}
