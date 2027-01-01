using System.Diagnostics;

namespace Bannister.Services;

/// <summary>Serializes page builders while allowing a newer request to cancel an older one.</summary>
internal sealed class VideoExperimentLoadCoordinator
{
    private readonly SemaphoreSlim _builders = new(1, 1);
    private readonly Action<bool> _lock;
    private readonly Action<string> _show;
    private readonly Action _hide;
    private readonly Func<Exception, Task> _error;
    private readonly Action<string> _log;
    private Load? _current;
    private long _version;
    public bool IsLoading => _current != null;

    public VideoExperimentLoadCoordinator(Action<bool> setLocked, Action<string> show,
        Action hide, Func<Exception, Task> error, Action<string>? log = null)
    { _lock = setLocked; _show = show; _hide = hide; _error = error; _log = log ?? (text => Debug.WriteLine(text)); }

    public async Task RunAsync(string label, Func<Load, Task> build)
    {
        var previous = _current;
        var load = new Load(this, ++_version, label);
        _current = load; previous?.Cancel();
        bool entered = false;
        var overlay = ShowDelayedAsync(load);
        Exception? failure = null;
        string outcome = "completed";
        try {
            _hide(); _lock(true);
            await _builders.WaitAsync(load.Token); entered = true;
            load.Check(); await build(load); load.Check();
        }
        catch (Exception) when (load.Token.IsCancellationRequested || !ReferenceEquals(_current, load))
        { outcome = "cancelled"; }
        catch (Exception ex) { failure = ex; outcome = "failed"; }
        finally {
            if (entered) _builders.Release();
            load.Cancel();
            await overlay;
            load.Finish(outcome);
            if (ReferenceEquals(_current, load)) {
                _current = null;
                try { _hide(); } finally { _lock(false); }
            }
            load.Dispose();
        }
        // Do not show stale errors or hold the lock while a native error dialog is open.
        if (failure != null && load.Version == _version) await _error(failure);
    }

    public void Cancel()
    {
        var current = _current; _current = null; ++_version;
        current?.Cancel();
        try { _hide(); } finally { _lock(false); }
    }

    private async Task ShowDelayedAsync(Load load)
    {
        try {
            await Task.Delay(150, load.Token);
            load.Check(); _show(load.Label);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { _log($"[Video Experiments timing] loading overlay failed: {ex}"); }
    }

    internal sealed class Load : IDisposable
    {
        private readonly VideoExperimentLoadCoordinator _owner;
        private readonly CancellationTokenSource _cancel = new();
        private readonly Stopwatch _total = Stopwatch.StartNew();
        private readonly List<(string Step, double Ms)> _steps = [];
        public long Version { get; }
        public string Label { get; }
        public CancellationToken Token => _cancel.Token;
        internal Load(VideoExperimentLoadCoordinator owner, long version, string label)
        { _owner = owner; Version = version; Label = label; }
        public void Check()
        {
            Token.ThrowIfCancellationRequested();
            if (!ReferenceEquals(_owner._current, this)) throw new OperationCanceledException(Token);
        }
        public async Task<T> MeasureAsync<T>(string step, Func<Task<T>> action)
        {
            Check(); var watch = Stopwatch.StartNew();
            try { var result = await action(); Check(); return result; }
            finally { Record(step, watch.Elapsed.TotalMilliseconds); }
        }
        public async Task MeasureAsync(string step, Func<Task> action)
        {
            Check(); var watch = Stopwatch.StartNew();
            try { await action(); Check(); }
            finally { Record(step, watch.Elapsed.TotalMilliseconds); }
        }
        public void Record(string step, double ms)
        {
            _steps.Add((step, ms));
            _owner._log($"[Video Experiments timing] #{Version} {Label} / {step}: {ms:F1} ms");
        }
        public async Task YieldAsync()
        { Check(); await Task.Delay(1, Token); Check(); }
        internal void Cancel() => _cancel.Cancel();
        internal void Finish(string outcome)
        {
            var slowest = _steps.Where(s => !s.Step.StartsWith("tab build:", StringComparison.Ordinal)).OrderByDescending(s => s.Ms).FirstOrDefault();
            _owner._log($"[Video Experiments timing] #{Version} {Label}: {outcome}, total {_total.Elapsed.TotalMilliseconds:F1} ms; slowest {slowest.Step ?? "none"} {slowest.Ms:F1} ms");
        }
        public void Dispose() => _cancel.Dispose();
    }
}
