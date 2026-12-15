using AlphaMode.Domain.Entities;

namespace AlphaMode.Application.Leagues.Interfaces;

public interface ILeagueQualificationActivationGate
{
    Task<string?> GetBlockAsync(CancellationToken token);
}
