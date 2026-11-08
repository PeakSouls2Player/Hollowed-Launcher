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
            // The model's textures are decoded here too, off the main thread, so the stage only uploads them (a boss's
            // normal maps took 20-40 ms each on the main thread: 130-140 ms first frames on Bosses and Merchants).
            var task = Task.Run(async () =>
            {
                var loaded = await load().ConfigureAwait(false);
                CharacterAssets.PrepareTextures(loaded);
                return loaded;
            });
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
