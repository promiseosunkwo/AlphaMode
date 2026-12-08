namespace AlphaMode.Services;

// A newer selection invalidates earlier results, including their error and completion state.
internal sealed class ReadVersion
{
    private int version;

    public int Begin() => ++version;

    public bool IsCurrent(int request) => request == version;
}
