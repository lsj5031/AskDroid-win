using System.Text;

namespace AskDroid.Services;

/// <summary>Coalesces background stream deltas for fixed-rate UI draining.</summary>
internal sealed class TextDeltaBuffer
{
    private readonly object _lock = new();
    private readonly StringBuilder _pending = new();

    public void Append(string text)
    {
        if (string.IsNullOrEmpty(text))
            return;

        lock (_lock)
            _pending.Append(text);
    }

    public string Drain()
    {
        lock (_lock)
        {
            if (_pending.Length == 0)
                return string.Empty;

            var text = _pending.ToString();
            _pending.Clear();
            return text;
        }
    }

    public void Clear()
    {
        lock (_lock)
            _pending.Clear();
    }
}
