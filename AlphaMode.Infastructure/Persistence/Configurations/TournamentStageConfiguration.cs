using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class TournamentStageConfiguration : IEntityTypeConfiguration<TournamentStage>
{
    public void Configure(EntityTypeBuilder<TournamentStage> builder)
    {
        builder.ToTable("TournamentStages", table =>
        {
            table.HasCheckConstraint("CK_TournamentStages_ChampionshipDraw",
                "([ChampionshipDrawPreparedAtUtc] IS NULL AND [ChampionshipDrawVersion] IS NULL) OR " +
                "([Kind] = 2 AND [ChampionshipDrawPreparedAtUtc] IS NOT NULL AND [ChampionshipDrawVersion] IS NOT NULL AND [ChampionshipDrawVersion] > 0)");
            table.HasCheckConstraint("CK_TournamentStages_ChampionConfirmation",
                "([ChampionConfirmedAtUtc] IS NULL AND [ChampionRegistrationId] IS NULL) OR " +
                "([Kind] = 2 AND [ChampionConfirmedAtUtc] IS NOT NULL AND [ChampionRegistrationId] IS NOT NULL " +
                "AND [ChampionshipDrawPreparedAtUtc] IS NOT NULL AND [ChampionConfirmedAtUtc] >= [ChampionshipDrawPreparedAtUtc])");
            table.HasCheckConstraint("CK_TournamentStages_Ordinal", "[Ordinal] >= 1");
            table.HasCheckConstraint("CK_TournamentStages_Entrants",
                "([Kind] = 1 AND [RequiredEntrants] IS NULL) OR ([Kind] = 2 AND [RequiredEntrants] IS NOT NULL AND [RequiredEntrants] >= 2)");
        });
        builder.HasOne<TournamentStageParticipant>().WithMany()
            .HasForeignKey(x => new { StageId = x.Id, RegistrationId = x.ChampionRegistrationId })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasAlternateKey(stage => new { stage.TournamentId, stage.Id });
        builder.HasIndex(stage => new { stage.TournamentId, stage.Ordinal }).IsUnique();
        builder.HasIndex(stage => stage.TournamentId, "IX_TournamentStages_Championship")
            .IsUnique().HasFilter("[Kind] = 2");
        builder.HasOne(stage => stage.Tournament).WithMany(tournament => tournament.Stages)
            .HasForeignKey(stage => stage.TournamentId).OnDelete(DeleteBehavior.Restrict);
    }
}
