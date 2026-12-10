using AlphaMode.Application.Tournaments.Services;

namespace AlphaMode.Application.Tests.Support;

internal sealed class TestActor(string? userId, bool admin = false) : IQualificationAdministrator
{
    internal static TestActor Admin { get; } = new("test-admin", true);

    public Task<string?> GetAdministratorIdAsync() => Task.FromResult(admin ? userId : null);
    public Task<string?> GetUserIdAsync() => Task.FromResult(userId);
}