namespace DSCollection.Launcher.UI.Render;

/// <summary>
/// The last few model loads by key, finished or still running: showing a model again (or one preloaded as the next
/// in a list) takes it from here, and a page that asks while its load is under way waits for that same load instead of
/// starting another. Older ones drop out past <paramref name="capacity"/>, so memory stays bounded; failed loads are
/// not kept.
/// </summary>
public sealed class RecentLoads<T>(int capacity) where T : class
{
    readonly LinkedList<(string Key, Task<T?> Load)> _order = new();
    readonly Dictionary<string, LinkedListNode<(string Key, Task<T?> Load)>> _byKey = new();
    readonly Lock _lock = new();

    /// <summary>The load for <paramref name="key"/>, started on the thread pool with <paramref name="load"/> if not already known.</summary>
    public Task<T?> GetOrAdd(string key, Func<Task<T?>> load)
    {
        lock (_lock)
        {
            if (_byKey.TryGetValue(key, out var node))
            {
                _order.Remove(node);
                if (!node.Value.Load.IsFaulted && !node.Value.Load.IsCanceled)
                {
                    _order.AddFirst(node);
                    return node.Value.Load;
                }
                _byKey.Remove(key);
            }
            var task = Task.Run(load);
            _byKey[key] = _order.AddFirst((key, task));
            while (_order.Count > capacity && _order.Last is { } last)
            {
                _order.RemoveLast();
                _byKey.Remove(last.Value.Key);
            }
            return task;
        }
    }
}
