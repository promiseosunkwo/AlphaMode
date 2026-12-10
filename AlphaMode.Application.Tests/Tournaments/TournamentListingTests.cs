using AlphaMode.Application.Tests.Support;
using AlphaMode.Application.Tournaments.Services;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using AlphaMode.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tests.Tournaments;

public sealed class TournamentListingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PagingUsesNewestFirstAndBreaksCreationTiesByDescendingId(bool publicOnly)
    {
        await using var db = await SeedAsync();
        using var gate = new TournamentQualificationTests.TestRegistrationLock();
        var service = new TournamentService(db, new QualificationOptions(true), gate, TestActor.Admin);
        var pages = new List<Guid>();

        for (int page = 1; page <= (publicOnly ? 3 : 4); page++)
        {
            var result = (await service.GetPageAsync(page, 2, publicOnly)).Value!;
            Assert.Equal(publicOnly ? 5 : 7, result.TotalCount);
            pages.AddRange(result.Items.Select(t => t.Id));
        }

        var expected = publicOnly ? new[] { 5, 4, 3, 2, 1 } : new[] { 7, 6, 5, 4, 3, 2, 1 };
        Assert.Equal(expected.Select(Id), pages);
        Assert.Equal(pages.Count, pages.Distinct().Count());
        var last = (await service.GetPageAsync(99, 2, publicOnly)).Value!;
        Assert.Equal(publicOnly ? 3 : 4, last.Page);
        Assert.Equal(Id(1), Assert.Single(last.Items).Id);
    }

    [Fact]
    public async Task SearchAndSelectedStatusFilterBeforeCountingAndPaging()
    {
        await using var db = await SeedAsync();
        using var gate = new TournamentQualificationTests.TestRegistrationLock();
        var enabled = new TournamentService(db, new QualificationOptions(true), gate, TestActor.Admin);
        var disabled = new TournamentService(db, new QualificationOptions(false), gate, TestActor.Admin);

        var open = (await enabled.GetPageAsync(1, 1, true, TournamentStatus.RegistrationOpen, "eA fC")).Value!;
        Assert.Equal(2, open.TotalCount);
        Assert.Equal(Id(4), Assert.Single(open.Items).Id);
        Assert.Equal(TournamentEntryMode.TournamentWithQualifiers, open.Items[0].EntryMode);
        var byName = (await enabled.GetPageAsync(1, 9, false, search: "oPeN cuP")).Value!;
        Assert.Equal(new[] { Id(4), Id(2) }, byName.Items.Select(t => t.Id));
        var drafts = (await enabled.GetPageAsync(1, 20, false, TournamentStatus.Draft)).Value!;
        Assert.Equal(Id(7), Assert.Single(drafts.Items).Id);
        var publicDrafts = (await enabled.GetPageAsync(1, 9, true, TournamentStatus.Draft)).Value!;
        Assert.Empty(publicDrafts.Items);

        var direct = (await disabled.GetPageAsync(1, 9, true, TournamentStatus.RegistrationOpen)).Value!;
        Assert.Equal(1, direct.TotalCount);
        Assert.Equal(TournamentEntryMode.DirectEntry, Assert.Single(direct.Items).EntryMode);
        Assert.Equal(Id(2), direct.Items[0].Id);
    }

    private static async Task<ApplicationDbContext> SeedAsync()
    {
        var options = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseInMemoryDatabase(Guid.NewGuid().ToString()).Options;
        var db = new ApplicationDbContext(options);
        var game = TestData.Game("EA FC");
        var data = new[]
        {
            (1, "Oldest", TournamentStatus.Live, false),
            (3, "Upcoming Cup", TournamentStatus.Upcoming, false),
            (4, "Open Cup Qualifiers", TournamentStatus.RegistrationOpen, true),
            (2, "Open Cup", TournamentStatus.RegistrationOpen, false),
            (5, "Recently completed", TournamentStatus.Completed, false),
            (7, "Latest draft", TournamentStatus.Draft, false),
            (6, "Cancelled", TournamentStatus.Cancelled, false)
        };
        var tournaments = new List<Tournament>();
        foreach (var (number, name, status, qualifies) in data)
        {
            var tournament = TestData.Tournament(game, status);
            tournament.Id = Id(number);
            tournament.Name = name;
            tournament.Slug = $"test-{number}";
            tournament.EntryMode = qualifies ? TournamentEntryMode.TournamentWithQualifiers : TournamentEntryMode.DirectEntry;
            tournaments.Add(tournament);
        }

        db.AddRange(tournaments);
        await db.SaveChangesAsync();
        var day = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        foreach (var (entry, tournament) in data.Zip(tournaments))
            tournament.CreatedDate = day.AddDays(entry.Item1 is 3 or 4 ? 3 : entry.Item1);
        await db.SaveChangesAsync();
        return db;
    }

    private static Guid Id(int value) => Guid.Parse($"00000000-0000-0000-0000-{value:D12}");
}
