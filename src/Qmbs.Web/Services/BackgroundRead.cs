using Qmbs.Data.Analytics;

namespace Qmbs.Web.Services;

/// <summary>
/// A long database read running on a worker thread for one browser session (counting the tables, streaming a cohort's
/// history). It lives in the <see cref="Workspace"/>, so it keeps going when the user moves to another page and the page
/// picks the progress up again on return.
/// </summary>
public sealed class BackgroundRead(string title)
{
    private readonly CancellationTokenSource _cts = new();
    private DateTime _lastNotify;

    public string Title { get; } = title;
    public DateTime Started { get; } = DateTime.Now;
    public bool Running { get; private set; } = true;
    public bool Cancelled => _cts.IsCancellationRequested;
    public StreamProgress? Progress { get; private set; }
    public string? Stage { get; private set; }
    public string? Error { get; private set; }
    public CancellationToken Token => _cts.Token;

    /// <summary>Raised from the worker thread when something changed (at most about four times a second while streaming).</summary>
    public event Action? Changed;

    public void Cancel() => _cts.Cancel();

    public void Report(StreamProgress progress)
    {
        Progress = progress;
        Notify(force: false);
    }

    public void SetStage(string? stage)
    {
        Stage = stage;
        Notify(force: true);
    }

    public void Finish(string? error = null)
    {
        Error = error;
        Running = false;
        Notify(force: true);
    }

    /// <summary>Estimated time left from the fraction of vintages finished, or null before there is anything to go by.</summary>
    public TimeSpan? Remaining => Progress is { Fraction: > 0.02 and < 1 } p
        ? TimeSpan.FromSeconds(p.Elapsed.TotalSeconds * (1 - p.Fraction) / p.Fraction)
        : null;

    private void Notify(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastNotify < TimeSpan.FromMilliseconds(250)) return;
        _lastNotify = now;
        Changed?.Invoke();
    }
}
