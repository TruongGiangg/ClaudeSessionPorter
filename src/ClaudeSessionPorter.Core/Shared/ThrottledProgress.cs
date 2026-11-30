using System.Diagnostics;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Shared;

/// <summary>
/// Forwards progress at most once per interval so the UI dispatcher is not flooded.
/// Step changes, cancel-state changes and the final report are always forwarded.
/// </summary>
public sealed class ThrottledProgress : IProgress<PorterProgress>
{
    private readonly IProgress<PorterProgress>? _inner;
    private readonly long _intervalMs;
    private readonly Func<long> _nowMs;
    private PorterProgress? _last;
    private long _lastAtMs = long.MinValue;

    public ThrottledProgress(IProgress<PorterProgress>? inner, int intervalMs = 100, Func<long>? nowMs = null)
    {
        _inner = inner;
        _intervalMs = intervalMs;
        _nowMs = nowMs ?? (() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency);
    }

    public void Report(PorterProgress value)
    {
        if (_inner is null)
        {
            return;
        }

        var now = _nowMs();
        var mustSend = _last is null
            || value.StepIndex != _last.StepIndex
            || value.CanCancel != _last.CanCancel
            || value.DoneFiles >= value.TotalFiles
            || now - _lastAtMs >= _intervalMs;

        if (!mustSend)
        {
            return;
        }

        _last = value;
        _lastAtMs = now;
        _inner.Report(value);
    }
}
