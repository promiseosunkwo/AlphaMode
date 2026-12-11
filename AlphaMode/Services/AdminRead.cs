namespace AlphaMode.Services;

internal sealed class AdminRead : IDisposable
{
    private CancellationTokenSource? current;

    public CancellationToken Begin()
    {
        Dispose();
        current = new CancellationTokenSource();
        return current.Token;
    }

    public void Dispose()
    {
        current?.Cancel();
        current?.Dispose();
        current = null;
    }
}
