using AlphaMode.Application.Common.Interfaces;
using AlphaMode.Domain.Entities;
using AlphaMode.Domain.Enums;
using Microsoft.EntityFrameworkCore;

namespace AlphaMode.Application.Tournaments.Services;

public static class PublishedChampionshipMatches
{
    // Legacy rows keep their existing visibility rules. A championship row must pass this
    // predicate before it can be included in any non-administrative match projection.
    public static IQueryable<Match> WithPublishedChampionship(this IQueryable<Match> matches, IApplicationDbContext db) =>
        matches.Where(m => m.ChampionshipStageId == null ||
            (m.Tournament!.EntryMode == TournamentEntryMode.TournamentWithQualifiers &&
             m.Tournament.Status != TournamentStatus.Draft && m.Tournament.Status != TournamentStatus.Cancelled &&
             db.ChampionshipRounds.Any(r => r.TournamentId == m.TournamentId && r.StageId == m.ChampionshipStageId &&
                 r.Number == m.RoundNumber && r.PublishedAtUtc != null)));
}

public sealed class ChampionshipQueryService(IApplicationDbContext db, QualificationOptions options)
{
    public async Task<PublishedChampionship?> GetAsync(Guid tournamentId, string? authenticatedUserId = null,
        CancellationToken token = default)
    {
        if (!options.Enabled) return null;
        var stage = await db.TournamentStages.AsNoTracking()
            .Where(s => s.TournamentId == tournamentId && s.Kind == TournamentStageKind.Championship &&
                s.Tournament.EntryMode == TournamentEntryMode.TournamentWithQualifiers &&
                s.Tournament.Status != TournamentStatus.Draft && s.Tournament.Status != TournamentStatus.Cancelled)
            .Select(s => new
            {
                s.Id, s.Tournament.Name, s.Tournament.Status, s.RequiredEntrants, s.ChampionRegistrationId,
                s.ChampionConfirmedAtUtc,
                QualificationFinalized = db.TournamentStages.Any(q => q.TournamentId == tournamentId &&
                    q.Kind == TournamentStageKind.Qualification && q.QualificationFinalizedAtUtc != null)
            }).SingleOrDefaultAsync(token);
        if (stage is null) return null;

        Guid? player = null;
        if (stage.QualificationFinalized && !string.IsNullOrEmpty(authenticatedUserId))
        {
            player = await db.TournamentStageParticipants.AsNoTracking()
                .Where(p => p.StageId == stage.Id && p.Registration.Player.UserId == authenticatedUserId)
                .Select(p => (Guid?)p.Registration.PlayerId).SingleOrDefaultAsync(token);
        }

        var nodes = await (from n in db.ChampionshipBracketNodes.AsNoTracking()
                           join r in db.ChampionshipRounds.AsNoTracking() on new { n.StageId, Number = n.RoundNumber } equals new { r.StageId, r.Number }
                           where n.StageId == stage.Id && n.TournamentId == tournamentId && r.TournamentId == tournamentId &&
                               r.PublishedAtUtc != null
                           orderby n.RoundNumber, n.Position
                           select new { n.Id, n.RoundNumber, n.Position, n.FirstRegistrationId, n.SecondRegistrationId,
                               n.FirstPredecessorId, n.SecondPredecessorId }).ToListAsync(token);

        if (nodes.Count == 0)
            return new(stage.Name, stage.Status, stage.RequiredEntrants.GetValueOrDefault(), stage.QualificationFinalized, player, [], null, null, false);

        var publishedRegistrations = nodes.SelectMany(n => new[] { n.FirstRegistrationId, n.SecondRegistrationId })
            .OfType<Guid>().Distinct().ToArray();
        var entrants = await db.TournamentStageParticipants.AsNoTracking()
            .Where(p => p.StageId == stage.Id && publishedRegistrations.Contains(p.RegistrationId))
            .Select(p => new
            {
                p.RegistrationId, p.Registration.PlayerId, p.Registration.Player.GamerTag, p.ChampionshipSeed,
                Eligible = p.Registration.Player.IsActive && p.Registration.Status == TournamentRegistrationStatus.CheckedIn &&
                    !db.ChampionshipExclusions.Any(e => e.StageId == p.StageId && e.RegistrationId == p.RegistrationId)
            }).ToListAsync(token);
        var byRegistration = entrants.ToDictionary(e => e.RegistrationId);
        var byPlayer = entrants.ToDictionary(e => e.PlayerId);
        var publishedNodeIds = nodes.Select(n => n.Id).ToArray();
        var matches = await db.Matches.AsNoTracking().WithPublishedChampionship(db)
            .Where(m => m.ChampionshipStageId == stage.Id && m.TournamentId == tournamentId &&
                m.ChampionshipNodeId.HasValue && publishedNodeIds.Contains(m.ChampionshipNodeId.Value))
            .Select(m => new
            {
                m.Id, NodeId = m.ChampionshipNodeId!.Value, m.PlayerOneId, m.PlayerTwoId,
                m.ScheduledAt, m.Status, m.ResultType, m.WinnerId, UnderReview = m.ChampionshipDispute != null,
                WentToExtraTime = m.Score != null && m.Score.WentToExtraTime,
                OneScore = m.Score == null ? (int?)null : m.Score.PlayerOneScore,
                TwoScore = m.Score == null ? (int?)null : m.Score.PlayerTwoScore,
                OnePenalties = m.Score == null ? null : m.Score.PlayerOnePenaltyScore,
                TwoPenalties = m.Score == null ? null : m.Score.PlayerTwoPenaltyScore
            }).ToDictionaryAsync(m => m.NodeId, token);

        var cards = new Dictionary<Guid, PublishedChampionshipNode>();
        foreach (var node in nodes)
        {
            matches.TryGetValue(node.Id, out var match);
            var first = match?.PlayerOneId ?? EntryPlayer(node.FirstRegistrationId) ?? PredecessorWinner(node.FirstPredecessorId);
            var second = match?.PlayerTwoId ?? EntryPlayer(node.SecondRegistrationId) ?? PredecessorWinner(node.SecondPredecessorId);
            var bye = node.RoundNumber == 1 && (node.FirstRegistrationId.HasValue ^ node.SecondRegistrationId.HasValue);
            var held = match?.UnderReview == true ||
                IsHeld(node.FirstPredecessorId) || IsHeld(node.SecondPredecessorId);
            var winner = held ? null : bye ? first ?? second : match?.Status == MatchStatus.Completed ? match.WinnerId : null;
            cards.Add(node.Id, new(node.Id, node.Position, match?.Id, Entrant(first), Entrant(second),
                match?.Status, match?.ScheduledAt, match?.ResultType, match?.OneScore, match?.TwoScore,
                match?.OnePenalties, match?.TwoPenalties, winner, bye, held, match?.WentToExtraTime == true));
        }

        var rounds = nodes.GroupBy(n => n.RoundNumber).Select(g =>
            new PublishedChampionshipRound(g.Key, g.Select(n => cards[n.Id]).ToArray())).ToArray();
        var confirmed = stage.ChampionConfirmedAtUtc.HasValue && stage.ChampionRegistrationId is Guid championId &&
            byRegistration.ContainsKey(championId);
        var final = cards[nodes[^1].Id];
        var finalNumber = 0;
        for (var capacity = 1; capacity < stage.RequiredEntrants.GetValueOrDefault(); capacity *= 2)
            finalNumber++;
        var provisional = rounds[^1].Number == finalNumber && cards.Values.All(n => n.WinnerId.HasValue) &&
            final.WinnerId is Guid winnerId && byPlayer.TryGetValue(winnerId, out var winnerEntry) && winnerEntry.Eligible
            ? winnerEntry.GamerTag : null;
        var champion = confirmed ? byRegistration[stage.ChampionRegistrationId!.Value].GamerTag : provisional;
        var championIdForDisplay = confirmed ? byRegistration[stage.ChampionRegistrationId!.Value].PlayerId :
            provisional is null ? null : final.WinnerId;
        return new(stage.Name, stage.Status, stage.RequiredEntrants.GetValueOrDefault(), stage.QualificationFinalized,
            player, rounds, champion, championIdForDisplay, confirmed);

        Guid? EntryPlayer(Guid? registration) => registration is Guid id && byRegistration.TryGetValue(id, out var value) ? value.PlayerId : null;
        Guid? PredecessorWinner(Guid? predecessor) => predecessor is Guid id && cards.TryGetValue(id, out var card) ? card.WinnerId : null;
        bool IsHeld(Guid? predecessor) => predecessor is Guid id && cards.TryGetValue(id, out var card) && card.UnderReview;
        PublishedChampionshipEntrant? Entrant(Guid? id) => id is Guid key && byPlayer.TryGetValue(key, out var value)
            ? new(key, value.GamerTag, value.ChampionshipSeed) : null;
    }
}

public sealed record PublishedChampionship(string TournamentName, TournamentStatus Status, int Target, bool QualificationFinalized,
    Guid? ViewerFinalistId, IReadOnlyList<PublishedChampionshipRound> Rounds, string? Champion, Guid? ChampionId, bool ChampionConfirmed);

public sealed record PublishedChampionshipRound(int Number, IReadOnlyList<PublishedChampionshipNode> Nodes);

public sealed record PublishedChampionshipEntrant(Guid Id, string Name, int? Seed);

public sealed record PublishedChampionshipNode(Guid Id, int Position, Guid? MatchId,
    PublishedChampionshipEntrant? One, PublishedChampionshipEntrant? Two, MatchStatus? Status, DateTime? ScheduledAt,
    MatchResultType? ResultType, int? OneScore, int? TwoScore, int? OnePenalties, int? TwoPenalties, Guid? WinnerId,
    bool IsBye, bool UnderReview, bool WentToExtraTime);
