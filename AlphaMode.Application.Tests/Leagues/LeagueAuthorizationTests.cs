using AlphaMode.Application.Leagues;
using AlphaMode.Application.Tests.Support;
using AlphaMode.Services;

namespace AlphaMode.Application.Tests.Leagues;

public sealed class LeagueAuthorizationTests
{
    [Fact]
    public async Task EveryPermissionRequiresAnAuthenticatedAdministratorId()
    {
        foreach (var permission in Enum.GetValues<LeaguePermission>())
        {
            Assert.Equal("test-admin", await new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants).GetAuthorizedActorIdAsync(permission));
            Assert.Null(await new LeagueAuthorization(new TestActor("player")).GetAuthorizedActorIdAsync(permission));
            Assert.Null(await new LeagueAuthorization(new TestActor(null)).GetAuthorizedActorIdAsync(permission));
            Assert.Null(await new LeagueAuthorization(new TestActor(" ", admin: true)).GetAuthorizedActorIdAsync(permission));
        }

        Assert.Null(await new LeagueAuthorization(TestActor.Admin, TestAdministrativeGrants.AllFixtureGrants).GetAuthorizedActorIdAsync((LeaguePermission)999));
    }
}
