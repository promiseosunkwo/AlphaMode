using AlphaMode.Services;

namespace AlphaMode.Application.Tests.Support;

internal sealed class TestAdministrativeGrants(params string[] permitted) : IAdministrativeGrantReader
{
    internal static readonly IAdministrativeGrantReader AllFixtureGrants =
        new TestAdministrativeGrants(AdministrativeGrantManagementService.AvailableGrants.ToArray());

    public Task<bool> HasGrantAsync(string administratorId, string grant) =>
        Task.FromResult(permitted.Contains(grant, StringComparer.Ordinal));
}
