using System.IO.Pipes;
using System.Text;
using DSCollection.Core.Model;

namespace DSCollection.Core.Overlay;

/// <summary>The launcher's side of the overlay link, as the travel flow sees it.</summary>
public interface IOverlayLink
{
    /// <summary>Raised on the link's reader thread for every message from the game.</summary>
    event Action<OverlayEvent>? Received;

    /// <summary>The game on the other end, once it said hello; null while nothing is connected.</summary>
    Game? ConnectedGame { get; }

    /// <summary>Sends text made by <see cref="OverlayProtocol"/>. Dropped while nothing is connected.</summary>
    Task SendAsync(string text, CancellationToken ct = default);

    /// <summary>
    /// Whether the connected game can quit to its title on a quitout (its hello lists the "quit" call). DS2 and DSR builds
    /// whose game calls are off do not: a quitout there is never answered.
    /// </summary>
    bool CanQuitToTitle => true;
}

/// <summary>
/// Serves \\.\pipe\DSCollection.Overlay for dscboot.dll's overlay. One game at a time: the
/// Collection runs one game at a time, and a new connection replaces a dead one. On hello it
/// sends the current character and destinations, so a game started outside a travel still
/// gets a full overlay.
/// </summary>
public sealed class OverlayHost : IOverlayLink, IAsyncDisposable
{
    private readonly string _pipeName;
    private readonly CancellationTokenSource _stop = new();
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private Task? _loop;
    private NamedPipeServerStream? _current;
    private Game? _game;
    private int? _gamePid;
    private IReadOnlySet<string>? _calls;

    public OverlayHost(string? pipeName = null) => _pipeName = pipeName ?? OverlayProtocol.ActivePipeName;

    public event Action<OverlayEvent>? Received;

    /// <summary>An inventory batch from the game did not add up and was dropped (why, for the log); the next one is used.</summary>
    public event Action<string>? Dropped;

    public Game? ConnectedGame => _game;

    /// <summary>The connected game's process id from its hello; null while nothing is connected.</summary>
    public int? GameProcessId => _gamePid;

    /// <summary>Whether the connected game's hello listed the "quit" call (a quitout to its title).</summary>
    public bool CanQuitToTitle => _calls?.Contains("quit") == true;

    /// <summary>Whether the connected game's hello listed "box": launcher box moves apply inside it (dscboot inv_apply.h).</summary>
    public bool CanMoveBox => _calls?.Contains("box") == true;

    /// <summary>Whether the connected game's hello listed "equip": launcher equipment changes apply inside it (dscboot inv_apply.h).</summary>
    public bool CanEquip => _calls?.Contains("equip") == true;

    private TaskCompletionSource<IReadOnlyList<uint>> _nextEquip = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Puts the item (type nibble, raw id) on in equip slot <paramref name="slot"/> of the running game, or takes off what
    /// slot <paramref name="slot"/> holds (<paramref name="put"/> false; <paramref name="id"/> is what it holds now). Waits for
    /// the game's answer, then for the equip stream to show it (the DLL sends "equip" on every change).
    /// </summary>
    public async Task<(bool Ok, string Message)> EquipAsync(bool put, int slot, int type, int id, TimeSpan? timeout = null)
    {
        if (_game is not Game game || !CanEquip) return (false, "the running game does not take equipment changes");
        int seq = Interlocked.Increment(ref _moveSeq);
        var answer = new TaskCompletionSource<OverlayEvent.InventoryApplied>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingMoves[seq] = answer;
        var next = _nextEquip.Task;
        try { await SendAsync(OverlayProtocol.EquipChange(put, game, seq, slot, type, id)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { _pendingMoves.TryRemove(seq, out _); return (false, $"the game could not be reached ({ex.Message})"); }
        if (await Task.WhenAny(answer.Task, Task.Delay(timeout ?? TimeSpan.FromSeconds(6))).ConfigureAwait(false) != answer.Task)
        { _pendingMoves.TryRemove(seq, out _); return (false, "the game did not answer"); }
        var a = await answer.Task.ConfigureAwait(false);
        if (!a.Ok) return (false, a.Why);
        if (await Task.WhenAny(next, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false) != next)
            return (true, "done in game; its equipment has not been read back yet");
        return (true, "");
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, TaskCompletionSource<OverlayEvent.InventoryApplied>> _pendingMoves = new();
    private int _moveSeq;
    private TaskCompletionSource _nextBatch = NewSignal();
    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// A launcher box move applied inside the running game: sends box_put / box_take, waits for the game's answer, then
    /// for the inventory batch that shows it (the DLL sends one on every change). <paramref name="type"/> / <paramref name="id"/>
    /// as inv_live's records. Fails (nothing changed) on the game's refusal, a timeout or a lost link.
    /// </summary>
    public async Task<(bool Ok, string Message)> MoveBoxAsync(bool put, int type, int id, int qty, TimeSpan? timeout = null)
    {
        if (_game is not Game game || !CanMoveBox) return (false, "the running game does not take box moves");
        int seq = Interlocked.Increment(ref _moveSeq);
        var answer = new TaskCompletionSource<OverlayEvent.InventoryApplied>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingMoves[seq] = answer;
        var batch = _nextBatch.Task;
        try { await SendAsync(OverlayProtocol.BoxMove(put, game, seq, type, id, qty)).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException) { _pendingMoves.TryRemove(seq, out _); return (false, $"the game could not be reached ({ex.Message})"); }
        var wait = timeout ?? TimeSpan.FromSeconds(6);
        if (await Task.WhenAny(answer.Task, Task.Delay(wait)).ConfigureAwait(false) != answer.Task)
        { _pendingMoves.TryRemove(seq, out _); return (false, "the game did not answer"); }
        var a = await answer.Task.ConfigureAwait(false);
        if (!a.Ok) return (false, a.Why);
        // Confirmed by what the game now holds: the next inventory batch (a batch already on its way counts too).
        if (await Task.WhenAny(batch, Task.Delay(TimeSpan.FromSeconds(3))).ConfigureAwait(false) != batch)
            return (true, "done in game; its inventory has not been read back yet");
        return (true, "");
    }

    /// <summary>
    /// Answer every hello with the launcher line advertising "overlay", so F1 brings the launcher up over the game
    /// (<see cref="OverlayEvent.LauncherOverlayRequested"/>) instead of the DLL's built-in panel.
    /// </summary>
    public bool AdvertiseLauncherOverlay { get; set; }

    /// <summary>The pid sent in the launcher line; the DLL lets this process take the foreground. Defaults to this process.</summary>
    public int LauncherProcessId { get; set; } = Environment.ProcessId;

    /// <summary>Asked for on every hello. Null = send nothing.</summary>
    public Func<OverlayCharacter?>? CharacterProvider { get; set; }

    /// <summary>Asked for on every hello: the lit bonfires of all three games.</summary>
    public Func<IReadOnlyList<OverlayDestination>>? DestinationProvider { get; set; }

    /// <summary>Asked for on every hello and by <see cref="SendStateAsync"/>: the connected game's map.</summary>
    public Func<Game, OverlayMap?>? MapProvider { get; set; }

    public void Start() => _loop ??= Task.Run(() => RunAsync(_stop.Token));

    private async Task RunAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream server;
            try
            {
                server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous);
            }
            catch (IOException)
            {
                // Another host owns the pipe (dsc boot --overlay, or a second launcher): try again until it lets go.
                try { await Task.Delay(2000, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { return; }
                continue;
            }
            try
            {
                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);
                _current = server;
                await ReadAsync(server, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            catch (IOException) { }  // the game exited or crashed; wait for the next one
            finally
            {
                _current = null;
                _game = null;
                _gamePid = null;
                _calls = null;
                foreach (var p in _pendingMoves.Values) p.TrySetResult(new OverlayEvent.InventoryApplied(0, false, "the game closed"));
                _pendingMoves.Clear();
                await server.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    private async Task ReadAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using var reader = new StreamReader(server, new UTF8Encoding(false), false, 4096, leaveOpen: true);
        var inventory = new LiveInventoryAssembler();
        while (!ct.IsCancellationRequested)
        {
            var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
            if (line is null) return;
            if (OverlayProtocol.Parse(line) is not { } message) continue;
            // The inventory comes in chunks: only the whole batch goes on.
            if (message is OverlayEvent.InventoryBegin or OverlayEvent.InventoryPart or OverlayEvent.InventoryEnd)
            {
                if (inventory.Feed(message) is { } whole) { Received?.Invoke(whole); Interlocked.Exchange(ref _nextBatch, NewSignal()).TrySetResult(); }
                else if (message is OverlayEvent.InventoryEnd && inventory.Dropped is { } why) Dropped?.Invoke(why);
                continue;
            }
            if (message is OverlayEvent.Equipped eq) Interlocked.Exchange(ref _nextEquip, new(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult(eq.Ids);
            if (message is OverlayEvent.InventoryApplied applied)
            {
                if (_pendingMoves.TryRemove(applied.Seq, out var waiting)) waiting.TrySetResult(applied);
                continue;
            }
            if (message is OverlayEvent.Hello hello)
            {
                _game = hello.Game;
                _gamePid = hello.ProcessId;
                _calls = hello.Calls;
                if (AdvertiseLauncherOverlay)
                    await SendAsync(OverlayProtocol.Launcher(LauncherProcessId, "travel", "overlay"), ct).ConfigureAwait(false);
                await SendStateAsync(ct).ConfigureAwait(false);
            }
            Received?.Invoke(message);
        }
    }

    /// <summary>Sends the character and destinations again, e.g. after the launcher re-read a save.</summary>
    public async Task SendStateAsync(CancellationToken ct = default)
    {
        if (CharacterProvider?.Invoke() is { } character)
            await SendAsync(OverlayProtocol.Character(character), ct).ConfigureAwait(false);
        if (DestinationProvider is { } destinations)
            await SendAsync(OverlayProtocol.Destinations(destinations()), ct).ConfigureAwait(false);
        if (_game is Game game && MapProvider?.Invoke(game) is { } map)
            await SendAsync(OverlayProtocol.Map(map), ct).ConfigureAwait(false);
    }

    public async Task SendAsync(string text, CancellationToken ct = default)
    {
        var pipe = _current;
        if (pipe is null || !pipe.IsConnected) return;
        var bytes = Encoding.UTF8.GetBytes(text);
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(bytes, ct).ConfigureAwait(false);
            await pipe.FlushAsync(ct).ConfigureAwait(false);
        }
        catch (IOException) { }  // the game went away mid-write; the reader loop notices
        catch (ObjectDisposedException) { }
        finally
        {
            _writeLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        if (_loop is not null)
        {
            try { await _loop.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
        _stop.Dispose();
        _writeLock.Dispose();
    }
}
