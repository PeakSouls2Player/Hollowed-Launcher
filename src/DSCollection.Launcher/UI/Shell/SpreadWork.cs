using System.Collections.Concurrent;
using System.Diagnostics;
using Godot;

namespace DSCollection.Launcher.UI.Shell;

/// <summary>
/// Main-thread work spread over frames: posted from any thread, run in order at the start of each frame for at most
/// <see cref="BudgetMs"/> (always at least one item), so a burst of small jobs (a page's pictures arriving together)
/// does not make one long frame. For work that must happen on the main thread but need not happen this frame.
/// </summary>
public static class SpreadWork
{
    const double BudgetMs = 6;
    static readonly ConcurrentQueue<Action> Queue = new();
    static int _hooked;

    public static void Post(Action work)
    {
        Queue.Enqueue(work);
        if (Interlocked.Exchange(ref _hooked, 1) == 0) Callable.From(Hook).CallDeferred();
    }

    static void Hook() => ((SceneTree)Engine.GetMainLoop()).ProcessFrame += Drain;

    static void Drain()
    {
        if (Queue.IsEmpty) return;
        var sw = Stopwatch.StartNew();
        for (int n = 0; (n == 0 || sw.Elapsed.TotalMilliseconds < BudgetMs) && Queue.TryDequeue(out var work); n++)
        {
            try { work(); }
            catch (Exception ex) { GD.PushError($"Spread work: {ex}"); }
        }
        if (sw.Elapsed.TotalMilliseconds > 3) PerfProbe.Note("spread work drain", sw.Elapsed.TotalMilliseconds);
    }
}
