using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Options;
using Proof.Domain;
using Proof.Models;

namespace Proof.Services;

/// <summary>
/// Reduced motion (SPEC Design Brief → Motion). Starts from the platform setting; on Skia desktop that query always
/// reports animations on, so the palette also offers a switch.
/// </summary>
public interface IMotion
{
    bool Reduced { get; }
    void SetReduced(bool reduced);
    event EventHandler? Changed;
    /// <summary>The current setting, then every change, for MVUX feeds.</summary>
    IAsyncEnumerable<bool> Watch(CancellationToken ct);
}

public sealed class Motion : IMotion
{
    public Motion() => Reduced = !new Windows.UI.ViewManagement.UISettings().AnimationsEnabled;

    public bool Reduced { get; private set; }

    public event EventHandler? Changed;

    public void SetReduced(bool reduced)
    {
        if (Reduced == reduced) return;
        Reduced = reduced;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async IAsyncEnumerable<bool> Watch([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<bool>();
        void OnChanged(object? sender, EventArgs e) => channel.Writer.TryWrite(Reduced);
        Changed += OnChanged;
        try
        {
            yield return Reduced;
            await foreach (var r in channel.Reader.ReadAllAsync(ct)) yield return r;
        }
        finally
        {
            Changed -= OnChanged;
        }
    }
}

/// <summary>
/// The workbench store: the single writer of <see cref="WorkbenchState"/> (SPEC Spec Graph: commands only).
/// Every transition is a pure <see cref="WorkbenchRules"/> call; this class adds the simulated tools' latency,
/// the proof-load ramp, the hold-to-sign timer and toast expiry. Models read it through <see cref="Watch"/>.
/// </summary>
public interface IWorkbench
{
    WorkbenchState State { get; }
    IAsyncEnumerable<WorkbenchState> Watch(CancellationToken ct);
    void Update(Func<WorkbenchState, WorkbenchState> transition);
    Task ScanAsync();
    Task CaptureAsync();
    Task RunTestAsync(bool whatIf);
    void HoldStart();
    void HoldEnd();
    void Reset();
    /// <summary>Loads the stored record once; after a failure the next call tries again (the Records Retry).</summary>
    Task EnsureLoadedAsync();
}

public sealed class WorkbenchStore : IWorkbench
{
    private const int ToastMs = 4200;
    private readonly object _gate = new();
    private readonly List<Channel<WorkbenchState>> _subscribers = [];
    private readonly SemaphoreSlim _saving = new(1, 1);
    private readonly IClock clock;
    private readonly IMotion motion;
    private readonly IOptions<MeasurementConfig> config;
    private readonly IRecordStore records;
    private readonly ILogger<WorkbenchStore> log;
    private WorkbenchState _state = WorkbenchRules.Fresh();
    private CancellationTokenSource _hold = new();
    private Task? _load;
    private volatile bool _loaded;
    private int _captures;
    private int _saveSeq;

    public WorkbenchStore(IClock clock, IMotion motion, IOptions<MeasurementConfig> config, IRecordStore records, ILogger<WorkbenchStore> log)
    {
        (this.clock, this.motion, this.config, this.records, this.log) = (clock, motion, config, records, log);
        // Start loading at launch; a failure is shown by Records (which awaits this) and by the header save status.
        _ = EnsureLoadedAsync().ContinueWith(t => log.LogWarning(t.Exception, "Record load failed"), TaskContinuationOptions.OnlyOnFaulted);
    }

    public Task EnsureLoadedAsync()
    {
        lock (_gate)
        {
            if (_load is null || _load.IsFaulted) _load = LoadCoreAsync();
            return _load;
        }
    }

    private async Task LoadCoreAsync()
    {
        Update(s => WorkbenchRules.SetSave(s, SaveState.Saving));
        try
        {
            var stored = await records.LoadAsync(CancellationToken.None);
            Update(s => WorkbenchRules.SetSave(stored is null ? s : WorkbenchRules.Restore(s, stored), SaveState.Saved));
            _loaded = true;
        }
        catch
        {
            Update(s => WorkbenchRules.SetSave(s, SaveState.Failed));
            throw;
        }
        // Work done while the load ran is written now that the stored copy has been read.
        if (!State.Events.IsEmpty) _ = PersistAsync();
    }

    /// <summary>
    /// Writes the latest record. Saves are serialised and coalesced: a save that finds a newer one queued behind it
    /// skips, so a burst of transitions costs one write. Nothing is written until the stored copy has loaded,
    /// so a failed load never overwrites it.
    /// </summary>
    private async Task PersistAsync()
    {
        var seq = Interlocked.Increment(ref _saveSeq);
        if (!_loaded) return;
        Update(s => WorkbenchRules.SetSave(s, SaveState.Saving));
        await _saving.WaitAsync();
        try
        {
            if (seq != Volatile.Read(ref _saveSeq)) return;
            await records.SaveAsync(WorkbenchRules.Snapshot(State), CancellationToken.None);
            if (seq == Volatile.Read(ref _saveSeq)) Update(s => WorkbenchRules.SetSave(s, SaveState.Saved));
        }
        catch (Exception e)
        {
            log.LogWarning(e, "Record save failed");
            Update(s => WorkbenchRules.SetSave(s, SaveState.Failed));
        }
        finally
        {
            _saving.Release();
        }
    }

    public WorkbenchState State { get { lock (_gate) return _state; } }

    public async IAsyncEnumerable<WorkbenchState> Watch([EnumeratorCancellation] CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<WorkbenchState>(new UnboundedChannelOptions { SingleReader = true });
        lock (_gate)
        {
            _subscribers.Add(channel);
            channel.Writer.TryWrite(_state);
        }
        try
        {
            while (await channel.Reader.WaitToReadAsync(ct))
            {
                // Coalesce bursts (the load ramp) to the latest state.
                var latest = default(WorkbenchState);
                while (channel.Reader.TryRead(out var next)) latest = next;
                if (latest is not null) yield return latest;
            }
        }
        finally
        {
            lock (_gate) _subscribers.Remove(channel);
        }
    }

    public void Update(Func<WorkbenchState, WorkbenchState> transition)
    {
        WorkbenchState before, after;
        lock (_gate)
        {
            before = _state;
            after = transition(before);
            if (ReferenceEquals(before, after) || before == after) return;
            _state = after;
            foreach (var s in _subscribers) s.Writer.TryWrite(after);
        }
        if (after.Toast is { } t && t.Id != before.Toast?.Id) _ = ExpireToast(t.Id);
        if (WorkbenchRules.RecordChanged(before, after)) _ = PersistAsync();
    }

    private async Task ExpireToast(int id)
    {
        await Task.Delay(ToastMs);
        Update(s => WorkbenchRules.DismissToast(s, id));
    }

    private int Ms(int full, int reduced) => motion.Reduced ? reduced : full;

    public async Task ScanAsync()
    {
        Update(WorkbenchRules.BeginScan);
        var s = State;
        if (s.Busy != Busy.Scanning || s.Active is not int part) return;
        await Task.Delay(Ms(1500, 300));
        Update(x => WorkbenchRules.CompleteScan(x, part, clock.Now));
    }

    public async Task CaptureAsync()
    {
        Update(WorkbenchRules.BeginCapture);
        var s = State;
        if (s.Busy != Busy.Capturing || s.Active is not int part) return;
        var point = s.Current!.Selected;
        await Task.Delay(Ms(950, 250));
        var every = config.Value.FailEvery;
        if (every > 0 && Interlocked.Increment(ref _captures) % every == 0)
        {
            log.LogInformation("Simulated read failure on {Tool}", Catalog.Points[point].Tool);
            Update(x => WorkbenchRules.CaptureFailed(x, part, point, clock.Now));
            return;
        }
        Update(x => WorkbenchRules.CompleteCapture(x, part, point, clock.Now));
    }

    /// <summary>Ramps the load to 80 kN over 2.4 s (instant with reduced motion), then records the result.</summary>
    public async Task RunTestAsync(bool whatIf)
    {
        Update(x => WorkbenchRules.BeginTest(x, whatIf));
        var s = State;
        if (s.Busy != Busy.Testing || s.Active is not int part) return;
        var duration = Ms(2400, 0);
        var start = Environment.TickCount64;
        while (duration > 0)
        {
            await Task.Delay(80);
            if (State.Busy != Busy.Testing || State.Active != part) return;
            var t = Math.Min(1, (Environment.TickCount64 - start) / (double)duration);
            if (t >= 1) break;
            Update(x => WorkbenchRules.TickLoad(x, Math.Round(t * Catalog.ProofLoadKn)));
        }
        Update(x => WorkbenchRules.CompleteTest(x, part, clock.Now));
    }

    /// <summary>Press-and-hold to sign: 1.1 s (0.2 s reduced). Lifting early cancels; nothing is signed.</summary>
    public void HoldStart()
    {
        Update(x => WorkbenchRules.SetHolding(x, true));
        if (!State.Holding) return;
        _hold.Cancel();
        _hold = new CancellationTokenSource();
        var ct = _hold.Token;
        _ = Task.Delay(Ms(1100, 200), ct).ContinueWith(t =>
        {
            if (!t.IsCanceled) Update(x => WorkbenchRules.Sign(x, clock.Now));
        }, TaskScheduler.Default);
    }

    public void HoldEnd()
    {
        _hold.Cancel();
        Update(x => x.Holding ? WorkbenchRules.SetHolding(x, false) : x);
    }

    public void Reset()
    {
        _hold.Cancel();
        // Reset clears the demo, stored record included; the save status carries over.
        Update(s => WorkbenchRules.Fresh() with { Save = s.Save });
    }
}
