using AlphaMode.Domain.Entities;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Leagues;

public sealed class LeagueConfigurationTests
{
    [Fact]
    public void TierUsesApprovedDefaultsAndStartsWithAnUnreconciledUnlockedRoster()
    {
        var tier = new LeagueTier();
        Assert.Equal(72, tier.InitialInvitationHours);
        Assert.Equal(48, tier.ReplacementInvitationHours);
        Assert.Equal(24, tier.ReplacementCutoffHours);
        Assert.Equal(0, tier.RosterRevision);
        Assert.Null(tier.ReconciledRosterRevision);
        Assert.Null(tier.RosterLockedAtUtc);
    }

    [Fact]
    public void LeagueForeignKeysRestrictDeletionAndRevisionsAreConcurrencyTokens()
    {
        using var db = new ApplicationDbContext(new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer("Server=localhost;Database=UnusedLeagueMetadata;Integrated Security=true").Options);

        Type[] entities = [typeof(LeagueSeason), typeof(LeagueTier), typeof(LeagueMembership), typeof(QualificationRule),
            typeof(LeagueQualificationRun), typeof(LeagueQualificationCandidate), typeof(LeagueTransferRequest),
            typeof(LeagueTransferLeg), typeof(LeagueSeatReservation), typeof(TournamentInvitation),
            typeof(MembershipTransferHistory), typeof(LeagueUnderfilledApproval), typeof(LeagueNotificationOutbox)];
        foreach (var entity in entities)
        {
            var model = db.Model.FindEntityType(entity);
            Assert.NotNull(model);
            Assert.NotEmpty(model.GetForeignKeys());
            Assert.All(model.GetForeignKeys(), key => Assert.Equal(DeleteBehavior.Restrict, key.DeleteBehavior));
        }

        Assert.True(db.Model.FindEntityType(typeof(LeagueTier))!
            .FindProperty(nameof(LeagueTier.Version))!.IsConcurrencyToken);
    }
}
