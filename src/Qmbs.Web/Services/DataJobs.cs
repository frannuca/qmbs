using System.Text;

namespace Qmbs.Web.Services;

/// <summary>
/// Runs one long data job at a time (agency import, Ginnie Mae download, FRED fetch) on a worker thread, outside any
/// browser circuit, so that it keeps going when the user leaves the page or reloads it. Pages watch <see cref="Changed"/>
/// and read the log.
/// </summary>
public sealed class DataJobs
{
    private const int MaxLines = 400;
    private readonly Lock _gate = new();
    private readonly List<string> _lines = [];
    private CancellationTokenSource? _cts;
    private DateTime _lastNotify;

    public string? Title { get; private set; }
    public bool Running { get; private set; }
    public string? Error { get; private set; }
    public DateTime? Started { get; private set; }
    public DateTime? Finished { get; private set; }

    /// <summary>Incremented when a job finishes, so pages know to reload the database summary.</summary>
    public int Completed { get; private set; }

    /// <summary>Raised (from a worker thread) when the log or the state changes.</summary>
    public event Action? Changed;

    public IReadOnlyList<string> Lines
    {
        get { lock (_gate) return [.. _lines]; }
    }

    /// <summary>Starts <paramref name="work"/> unless a job is running; the writer it gets appends to the log.</summary>
    public bool TryStart(string title, Func<TextWriter, CancellationToken, Task> work)
    {
        CancellationToken token;
        lock (_gate)
        {
            if (Running) return false;
            Running = true;
            Title = title;
            Error = null;
            Started = DateTime.Now;
            Finished = null;
            _lines.Clear();
            _cts?.Dispose();
            _cts = new CancellationTokenSource();
            token = _cts.Token;
        }
        Notify(force: true);
        _ = Task.Run(async () =>
        {
            using var writer = new LogWriter(this);
            try
            {
                await work(writer, token);
                writer.WriteLine(token.IsCancellationRequested ? "cancelled" : "done");
            }
            catch (OperationCanceledException)
            {
                writer.WriteLine("cancelled");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                Error = ex.Message;
                writer.WriteLine($"failed: {ex.Message}");
            }
            finally
            {
                lock (_gate)
                {
                    Running = false;
                    Finished = DateTime.Now;
                    Completed++;
                }
                Notify(force: true);
            }
        }, CancellationToken.None);
        return true;
    }

    public void Cancel()
    {
        lock (_gate) _cts?.Cancel();
    }

    private void Append(string line)
    {
        lock (_gate)
        {
            _lines.Add($"{DateTime.Now:HH:mm:ss}  {line}");
            if (_lines.Count > MaxLines) _lines.RemoveRange(0, _lines.Count - MaxLines);
        }
        Notify(force: false);
    }

    /// <summary>At most a few renders per second while a job streams log lines.</summary>
    private void Notify(bool force)
    {
        var now = DateTime.UtcNow;
        if (!force && now - _lastNotify < TimeSpan.FromMilliseconds(250)) return;
        _lastNotify = now;
        Changed?.Invoke();
    }

    private sealed class LogWriter(DataJobs jobs) : TextWriter
    {
        private readonly StringBuilder _line = new();

        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                jobs.Append(_line.ToString().TrimEnd('\r'));
                _line.Clear();
            }
            else _line.Append(value);
        }

        public override void Write(string? value)
        {
            if (value is null) return;
            foreach (char c in value) Write(c);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Write('\n');
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _line.Length > 0)
            {
                jobs.Append(_line.ToString());
                _line.Clear();
            }
            base.Dispose(disposing);
        }
    }
}
