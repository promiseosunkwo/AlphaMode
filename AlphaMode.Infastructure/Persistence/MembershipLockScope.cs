using System.Threading;

namespace AlphaMode.Infrastructure.Persistence;

internal sealed class MembershipLockScope : IDisposable
{
    private enum LockKind { None, Tournament, League }
    private static readonly AsyncLocal<LockKind> Current = new();
    private readonly LockKind previous;

    private MembershipLockScope(LockKind kind)
    {
        previous = Current.Value;
        Current.Value = kind;
    }

    internal static bool HasLock => Current.Value != LockKind.None;
    internal static bool HasLeagueLock => Current.Value == LockKind.League;
    internal static MembershipLockScope EnterLeague() => new(LockKind.League);
    internal static MembershipLockScope EnterTournament() => new(LockKind.Tournament);

    public void Dispose() => Current.Value = previous;
}
