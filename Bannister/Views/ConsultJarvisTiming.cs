using System.Diagnostics;

namespace Bannister.Views;

// Counts and timings only: never log topics, evidence text, names or pasted replies.
internal sealed class ConsultJarvisTiming(string entry) : IDisposable
{
    private readonly Stopwatch _total = Stopwatch.StartNew();
    private readonly int _id = Interlocked.Increment(ref _nextId);
    private static int _nextId;
    public void Info(string detail) => Debug.WriteLine($"[Consult Jarvis timing #{_id}] {entry}: {detail}");
    public async Task<T> MeasureAsync<T>(string step, Func<Task<T>> work)
    {
        var watch = Stopwatch.StartNew();
        try { return await work(); }
        finally { Info($"{step}: {watch.Elapsed.TotalMilliseconds:F1} ms"); }
    }
    public void Measure(string step, Action work)
    {
        var watch = Stopwatch.StartNew();
        try { work(); }
        finally { Info($"{step}: {watch.Elapsed.TotalMilliseconds:F1} ms (UI thread={MainThread.IsMainThread})"); }
    }
    public void Dispose() => Info($"total: {_total.Elapsed.TotalMilliseconds:F1} ms");
}
