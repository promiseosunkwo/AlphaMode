using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

public class MatchConfiguration : IEntityTypeConfiguration<Match>
{
    public void Configure(EntityTypeBuilder<Match> builder)
    {
        builder.ToTable("Matches", table => table.HasCheckConstraint("CK_Matches_Qualification",
            "([QualificationRoundId] IS NULL AND [QualificationStageId] IS NULL AND [QualificationSlot] IS NULL AND [QualificationDispute] IS NULL) OR " +
            "([QualificationRoundId] IS NOT NULL AND [QualificationStageId] IS NOT NULL AND [TournamentId] IS NOT NULL AND [QualificationSlot] IS NOT NULL AND [QualificationSlot] > 0 AND [IsRanked] = 0)"));
        builder.ToTable("Matches", table => table.HasCheckConstraint("CK_Matches_Championship",
            "([ChampionshipStageId] IS NULL AND [ChampionshipNodeId] IS NULL AND [ChampionshipDispute] IS NULL) OR " +
            "([ChampionshipStageId] IS NOT NULL AND [ChampionshipNodeId] IS NOT NULL AND [TournamentId] IS NOT NULL " +
            "AND [QualificationStageId] IS NULL AND [Type] = 1)"));
        builder.HasOne<ChampionshipBracketNode>().WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.ChampionshipStageId, x.RoundNumber, x.ChampionshipNodeId })
            .HasPrincipalKey(x => new { x.TournamentId, x.StageId, x.RoundNumber, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => x.ChampionshipNodeId).IsUnique().HasFilter("[ChampionshipNodeId] IS NOT NULL");
        builder.Property(x => x.ChampionshipDispute).HasMaxLength(500);
        builder.HasOne(x => x.QualificationRound).WithMany()
            .HasForeignKey(x => new { x.TournamentId, x.QualificationStageId, x.QualificationRoundId })
            .HasPrincipalKey(x => new { x.TournamentId, x.StageId, x.Id })
            .OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(x => new { x.QualificationRoundId, x.QualificationSlot }).IsUnique()
            .HasFilter("[QualificationRoundId] IS NOT NULL");
        builder.HasIndex(x => new { x.QualificationStageId, x.QualificationRoundId, x.Id },
            "IX_Matches_QualificationAssignmentOwner").IsUnique().HasFilter(null);
        builder.HasIndex(x => new { x.QualificationStageId, x.QualificationRoundId, x.Status })
            .HasFilter("[QualificationStageId] IS NOT NULL");
        builder.Property(x => x.QualificationDispute).HasMaxLength(500);

        builder.HasKey(x => x.Id);
        builder.HasIndex(x => x.TournamentId);

        builder.Property(x => x.RoundNumber)
            .IsRequired();

        builder.Property(x => x.Status)
            .IsRequired();

        // The combined index supports the admin filters and upcoming-player match timeline.
        builder.HasIndex(x => new { x.Type, x.Status, x.ScheduledAt });

        // Friendlies have no tournament, so the game is stored directly on every match.
        builder.HasOne(x => x.Game)
            .WithMany(x => x.Matches)
            .HasForeignKey(x => x.GameId)
            .OnDelete(DeleteBehavior.Restrict);

        // Match result type: Played, Walkover or DoubleForfeit
        builder.Property(x => x.ResultType)
            .HasConversion<int>()
            .HasDefaultValue(MatchResultType.Played)
            .IsRequired();

        builder.Property(x => x.ForfeitReason)
            .HasConversion<int?>();

        builder.Property(x => x.ForfeitingPlayerId)
            .IsRequired(false);

        builder.Property(x => x.ForfeitNotes)
            .HasMaxLength(1000);

        builder.Property(x => x.ForfeitedAt)
            .IsRequired(false);


        builder.HasOne(x => x.Tournament)
            .WithMany(x => x.Matches)
            .HasForeignKey(x => x.TournamentId)
            .IsRequired(false)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(x => x.PlayerOne)
            .WithMany()
            .HasForeignKey(x => x.PlayerOneId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.PlayerTwo)
            .WithMany()
            .HasForeignKey(x => x.PlayerTwoId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Winner)
            .WithMany()
            .HasForeignKey(x => x.WinnerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(m => m.Score)
            .WithOne(s => s.Match)
            .HasForeignKey<MatchScore>(s => s.MatchId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

