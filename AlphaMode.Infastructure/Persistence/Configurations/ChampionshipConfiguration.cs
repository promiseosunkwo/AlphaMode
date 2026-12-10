using AlphaMode.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace AlphaMode.Infastructure.Persistence.Configurations;

public sealed class ChampionshipRoundConfiguration : IEntityTypeConfiguration<ChampionshipRound>
{
    public void Configure(EntityTypeBuilder<ChampionshipRound> builder)
    {
        builder.ToTable("ChampionshipRounds", table =>
            table.HasCheckConstraint("CK_ChampionshipRounds_Number", "[Number] BETWEEN 1 AND 7"));
        builder.HasKey(x => new { x.StageId, x.Number });
        builder.HasAlternateKey(x => new { x.TournamentId, x.StageId, x.Number });
        builder.HasOne<TournamentStage>().WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.StageId })
            .HasPrincipalKey(x => new { x.TournamentId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ChampionshipBracketNodeConfiguration : IEntityTypeConfiguration<ChampionshipBracketNode>
{
    public void Configure(EntityTypeBuilder<ChampionshipBracketNode> builder)
    {
        builder.ToTable("ChampionshipBracketNodes", table =>
        {
            table.HasCheckConstraint("CK_ChampionshipBracketNodes_Position", "[Position] BETWEEN 1 AND 64");
            table.HasCheckConstraint("CK_ChampionshipBracketNodes_Inputs",
                "([RoundNumber] = 1 AND [FirstPredecessorId] IS NULL AND [SecondPredecessorId] IS NULL " +
                "AND ([FirstRegistrationId] IS NOT NULL OR [SecondRegistrationId] IS NOT NULL) " +
                "AND ([FirstRegistrationId] IS NULL OR [SecondRegistrationId] IS NULL OR [FirstRegistrationId] <> [SecondRegistrationId])) OR " +
                "([RoundNumber] > 1 AND [FirstRegistrationId] IS NULL AND [SecondRegistrationId] IS NULL " +
                "AND [FirstPredecessorId] IS NOT NULL AND [SecondPredecessorId] IS NOT NULL " +
                "AND [FirstPredecessorId] <> [SecondPredecessorId] AND [FirstPredecessorId] <> [Id] AND [SecondPredecessorId] <> [Id])");
        });
        builder.HasKey(x => x.Id);
        builder.HasAlternateKey(x => new { x.StageId, x.Id });
        builder.HasAlternateKey(x => new { x.TournamentId, x.StageId, x.RoundNumber, x.Id });
        builder.HasIndex(x => new { x.StageId, x.RoundNumber, x.Position }).IsUnique();
        builder.Property(x => x.Version).IsRowVersion();

        builder.HasOne<ChampionshipRound>().WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.StageId, x.RoundNumber })
            .HasPrincipalKey(x => new { x.TournamentId, x.StageId, x.Number }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TournamentStageParticipant>().WithMany()
            .HasForeignKey(x => new { x.StageId, x.FirstRegistrationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<TournamentStageParticipant>().WithMany()
            .HasForeignKey(x => new { x.StageId, x.SecondRegistrationId }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ChampionshipBracketNode>().WithMany()
            .HasForeignKey(x => new { x.StageId, x.FirstPredecessorId })
            .HasPrincipalKey(x => new { x.StageId, x.Id }).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<ChampionshipBracketNode>().WithMany()
            .HasForeignKey(x => new { x.StageId, x.SecondPredecessorId })
            .HasPrincipalKey(x => new { x.StageId, x.Id }).OnDelete(DeleteBehavior.Restrict);
    }
}

public sealed class ChampionshipExclusionConfiguration : IEntityTypeConfiguration<ChampionshipExclusion>
{
    public void Configure(EntityTypeBuilder<ChampionshipExclusion> builder)
    {
        builder.HasKey(x => new { x.StageId, x.RegistrationId });
        builder.Property(x => x.Reason).HasMaxLength(500).IsRequired();
        builder.HasOne<TournamentStageParticipant>().WithMany()
            .HasForeignKey(x => new { x.StageId, x.RegistrationId }).OnDelete(DeleteBehavior.Restrict);
    }
}
