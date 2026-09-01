using System.Threading;

namespace AskDroid.Services;

/// <summary>Rejects asynchronous results superseded by a newer operation.</summary>
internal sealed class LatestOperationGate
{
    private int _version;

    public int Next() => Interlocked.Increment(ref _version);

    public bool IsCurrent(int version) => Volatile.Read(ref _version) == version;
}
