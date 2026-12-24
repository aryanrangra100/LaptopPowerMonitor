using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;

namespace LaptopPowerMonitor.Services;

public readonly record struct FpsProcessInfo(int Pid, string Name, double Fps, string Source);

public readonly record struct FpsSnapshot(
    bool IsAvailable,
    string StatusText,
    double Fps,
    double OnePctLowFps,
    double FrameTimeMs,
    int ActivePid,
    string ActiveProcessName,
    string SourceName,
    long TotalPresentEvents,
    IReadOnlyList<FpsProcessInfo> ActiveProcesses);

public sealed class FpsService : IDisposable
{
    private const string SessionName = "LaptopPowerMonitorFps";

    // Verified via `wevtutil gp` on Windows 11
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private static readonly Guid D3d9ProviderGuid = new("783ACA0A-790E-4D7F-8451-AA850511C6B9");
    private static readonly Guid DxgKrnlProviderGuid = new("802EC45A-1E99-4B83-9920-87C98277BA9D");

    // DXGI: Present_Start = 42, PresentMultiplaneOverlay_Start = 55
    private const int DxgiPresentStartId = 42;
    private const int DxgiMpoPresentStartId = 55;
    // D3D9: Present_Start = 1
    private const int D3d9PresentStartId = 1;
    // DxgKrnl: Present = 184 (Vulkan / OpenGL / DX12 fallback)
    private const int DxgKrnlPresentId = 184;

    private readonly int _selfPid = Environment.ProcessId;
    private readonly ConcurrentDictionary<int, FrameBucket> _dxgiBuckets = new();
    private readonly ConcurrentDictionary<int, FrameBucket> _d3d9Buckets = new();
    private readonly ConcurrentDictionary<int, FrameBucket> _dxgBuckets = new();
    private readonly ConcurrentDictionary<int, string> _procNames = new();
    private readonly List<double> _fpsHistory = new(60);

    private TraceEventSession? _session;
    private Thread? _thread;
    private volatile bool _running;
    private volatile bool _isAvailable;
    private string _status = "Starting FPS monitor...";

    private long _countDxgi42;
    private long _countDxgi55;
    private long _countD3d9;
    private long _countDxg184;

    private sealed class FrameBucket
    {
        public readonly object Lock = new();
        // True ETW event timestamp in milliseconds (relative to trace start) — immune to batch-flush jitter!
        public readonly List<double> EventMs = new(512);
        // Wall-clock stopwatch tick when we last received an event (for pruning stale processes)
        public long LastSeenSwTicks;
        public string LastEventTag = "";
    }

    public int TargetPid { get; set; } // 0 = Auto (Foreground / Most Active)

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

    public IReadOnlyList<double> RecentFpsHistory
    {
        get
        {
            lock (_fpsHistory) return _fpsHistory.ToList();
        }
    }

    public FpsService()
    {
        Start();
    }

    private void Start()
    {
        try
        {
            // Stop any orphaned session with the same name
            try
            {
                using var existing = TraceEventSession.GetActiveSession(SessionName);
                existing?.Stop();
            }
            catch { }

            _session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true,
                BufferSizeMB = 1 // Low latency buffer flushing
            };

            // Use Verbose (5) so level 0 (LogAlways) + everything else is captured, and exact Analytic | Events keyword masks
            _session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Verbose, 0x8000000000000002UL);
            _session.EnableProvider(D3d9ProviderGuid, TraceEventLevel.Verbose, 0x8000000000000002UL);
            // DxgKrnl Present keyword mask (0x08000000) catches Vulkan / OpenGL / DX12 without noisy Base events
            _session.EnableProvider(DxgKrnlProviderGuid, TraceEventLevel.Verbose, 0x08000000UL);

            _session.Source.Dynamic.All += OnDynamicEvent;

            _running = true;
            _isAvailable = true;
            _status = "ETW active (DXGI + MPO + D3D9 + DxgKrnl)";

            _thread = new Thread(() =>
            {
                try
                {
                    _session.Source.Process();
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        _isAvailable = false;
                        _status = $"FPS trace stopped: {ex.Message}";
                    }
                }
            })
            {
                IsBackground = true,
                Name = "LPM_ETW_FPS"
            };
            _thread.Start();
        }
        catch (UnauthorizedAccessException)
        {
            _isAvailable = false;
            _status = "Admin required for ETW FPS";
        }
        catch (Exception ex)
        {
            _isAvailable = false;
            _status = $"FPS unavailable: {ex.Message}";
        }
    }

    private void OnDynamicEvent(TraceEvent data)
    {
        if (!_running) return;
        int id = (int)data.ID;
        Guid prov = data.ProviderGuid;
        int pid = data.ProcessID;
        if (pid <= 4 || pid == _selfPid) return;

        double evMs = data.TimeStampRelativeMSec;
        if (double.IsNaN(evMs) || evMs < 0) return;

        long seenTicks = Stopwatch.GetTimestamp();

        if (prov == DxgiProviderGuid)
        {
            if (id == DxgiPresentStartId)
            {
                Interlocked.Increment(ref _countDxgi42);
                PushFrame(_dxgiBuckets, pid, evMs, seenTicks, "DXGI");
            }
            else if (id == DxgiMpoPresentStartId)
            {
                Interlocked.Increment(ref _countDxgi55);
                PushFrame(_dxgiBuckets, pid, evMs, seenTicks, "DXGI MPO");
            }
        }
        else if (prov == D3d9ProviderGuid && id == D3d9PresentStartId)
        {
            Interlocked.Increment(ref _countD3d9);
            PushFrame(_d3d9Buckets, pid, evMs, seenTicks, "D3D9");
        }
        else if (prov == DxgKrnlProviderGuid && id == DxgKrnlPresentId)
        {
            Interlocked.Increment(ref _countDxg184);
            PushFrame(_dxgBuckets, pid, evMs, seenTicks, "DxgKrnl");
        }
    }

    private static void PushFrame(ConcurrentDictionary<int, FrameBucket> map, int pid, double evMs, long seenTicks, string tag)
    {
        var bucket = map.GetOrAdd(pid, _ => new FrameBucket());
        lock (bucket.Lock)
        {
            // Ignore duplicate timestamps within 0.05 ms
            if (bucket.EventMs.Count == 0 || evMs > bucket.EventMs[^1] + 0.05)
                bucket.EventMs.Add(evMs);

            bucket.LastSeenSwTicks = seenTicks;
            bucket.LastEventTag = tag;

            // Keep ~6 seconds of history (cap 2000 frames per PID)
            double cutoff = evMs - 6000.0;
            if (bucket.EventMs.Count > 2000)
                bucket.EventMs.RemoveRange(0, bucket.EventMs.Count - 2000);
            else if (bucket.EventMs.Count > 2 && bucket.EventMs[0] < cutoff)
            {
                int remove = 0;
                while (remove < bucket.EventMs.Count - 1 && bucket.EventMs[remove] < cutoff)
                    remove++;
                if (remove > 0) bucket.EventMs.RemoveRange(0, remove);
            }
        }
    }

    private long _lastFlushTicks;

    public void FlushNow()
    {
        if (!_isAvailable || _session == null) return;
        long now = Stopwatch.GetTimestamp();
        if (now - Volatile.Read(ref _lastFlushTicks) < Stopwatch.Frequency / 8) return; // max ~8 Hz
        Volatile.Write(ref _lastFlushTicks, now);
        try { _session.Flush(); } catch { }
    }

    public FpsSnapshot Sample()
    {
        long totalEvents =
            Interlocked.Read(ref _countDxgi42) +
            Interlocked.Read(ref _countDxgi55) +
            Interlocked.Read(ref _countD3d9) +
            Interlocked.Read(ref _countDxg184);

        if (!_isAvailable)
        {
            PushHistory(0);
            return new FpsSnapshot(false, _status, 0, 0, 0, 0, "Unavailable", "", totalEvents, Array.Empty<FpsProcessInfo>());
        }

        long nowTicks = Stopwatch.GetTimestamp();
        long staleTicks = (long)(Stopwatch.Frequency * 1.8); // Prune promptly after 1.8s idle

        PruneMap(_dxgiBuckets, nowTicks, staleTicks);
        PruneMap(_d3d9Buckets, nowTicks, staleTicks);
        PruneMap(_dxgBuckets, nowTicks, staleTicks);

        // Collect all active PIDs, choosing best single source per PID so frames are NEVER double-counted
        var pids = new HashSet<int>();
        foreach (var k in _dxgiBuckets.Keys) pids.Add(k);
        foreach (var k in _d3d9Buckets.Keys) pids.Add(k);
        foreach (var k in _dxgBuckets.Keys) pids.Add(k);

        var activeList = new List<(int Pid, string Name, double Fps, double OnePctLow, double FrameMs, string Source)>();
        foreach (var pid in pids)
        {
            var stats = ComputePidStats(pid);
            if (stats == null || stats.Value.Fps < 0.5) continue;
            var name = GetProcName(pid);
            activeList.Add((pid, name, stats.Value.Fps, stats.Value.OnePctLow, stats.Value.FrameMs, stats.Value.Source));
        }

        var procInfos = activeList
            .Where(a => !IsIgnoredShellProcess(a.Name))
            .OrderByDescending(a => a.Fps)
            .Select(a => new FpsProcessInfo(a.Pid, a.Name, a.Fps, a.Source))
            .ToList();

        // Pick target process: explicit pin -> foreground PID -> highest-FPS non-shell app
        (int Pid, string Name, double Fps, double OnePctLow, double FrameMs, string Source)? chosen = null;

        if (TargetPid > 0)
        {
            chosen = activeList.FirstOrDefault(a => a.Pid == TargetPid);
            if (chosen.Value.Pid == 0) chosen = null;
        }

        if (chosen == null)
        {
            int fgPid = GetForegroundPid();
            if (fgPid > 4 && fgPid != _selfPid)
            {
                var fgMatch = activeList.FirstOrDefault(a => a.Pid == fgPid);
                if (fgMatch.Pid != 0) chosen = fgMatch;
            }
        }

        if (chosen == null)
        {
            var best = activeList
                .Where(a => !IsIgnoredShellProcess(a.Name))
                .OrderByDescending(a => a.Fps)
                .FirstOrDefault();
            if (best.Pid != 0) chosen = best;
        }

        string statusLine = $"ETW live · {totalEvents:N0} events (DXGI:{_countDxgi42}, MPO:{_countDxgi55}, D3D9:{_countD3d9}, Dxg:{_countDxg184})";

        if (chosen == null)
        {
            PushHistory(0);
            return new FpsSnapshot(true, statusLine, 0, 0, 0, 0, "Idle", "", totalEvents, procInfos);
        }

        var c = chosen.Value;
        PushHistory(c.Fps);
        return new FpsSnapshot(true, statusLine, c.Fps, c.OnePctLow, c.FrameMs, c.Pid, c.Name, c.Source, totalEvents, procInfos);
    }

    private (double Fps, double OnePctLow, double FrameMs, string Source)? ComputePidStats(int pid)
    {
        // Priority: DXGI (42/55) > D3D9 (1) > DxgKrnl (184) — zero double counting
        FrameBucket? bucket = null;
        if (_dxgiBuckets.TryGetValue(pid, out var dxgi) && HasRecentEvents(dxgi))
            bucket = dxgi;
        else if (_d3d9Buckets.TryGetValue(pid, out var d3d9) && HasRecentEvents(d3d9))
            bucket = d3d9;
        else if (_dxgBuckets.TryGetValue(pid, out var dxg) && HasRecentEvents(dxg))
            bucket = dxg;

        if (bucket == null) return null;

        double[] copy;
        string source;
        lock (bucket.Lock)
        {
            if (bucket.EventMs.Count < 2) return null;
            copy = bucket.EventMs.ToArray();
            source = bucket.LastEventTag;
        }

        double latestMs = copy[^1];
        // Short 600 ms rolling window of true ETW kernel timestamps for NVIDIA Alt+Z-like responsiveness
        double winStart = latestMs - 600.0;
        int startIdx = 0;
        while (startIdx < copy.Length - 1 && copy[startIdx] < winStart)
            startIdx++;

        int count = copy.Length - startIdx;
        if (count < 2) return null;

        double spanSec = (latestMs - copy[startIdx]) / 1000.0;
        if (spanSec < 0.04) return null;

        double fps = (count - 1) / spanSec;
        if (fps > 1000) fps = 1000;

        // 1% Low FPS across up to 5s of true frame-to-frame deltas
        double onePctLow = fps;
        double lowStart = latestMs - 5000.0;
        var deltas = new List<double>(copy.Length);
        for (int i = 1; i < copy.Length; i++)
        {
            if (copy[i] < lowStart) continue;
            double d = copy[i] - copy[i - 1];
            if (d >= 0.5 && d <= 2000.0) deltas.Add(d);
        }
        if (deltas.Count >= 10)
        {
            deltas.Sort();
            int idx99 = Math.Min(deltas.Count - 1, (int)Math.Floor(deltas.Count * 0.99));
            double slowMs = deltas[idx99];
            if (slowMs > 0.5) onePctLow = 1000.0 / slowMs;
        }

        double frameMs = fps > 0.1 ? 1000.0 / fps : 0;
        return (fps, onePctLow, frameMs, source);
    }

    private static bool HasRecentEvents(FrameBucket b)
    {
        return (Stopwatch.GetTimestamp() - Volatile.Read(ref b.LastSeenSwTicks)) < (long)(Stopwatch.Frequency * 1.2);
    }

    private static void PruneMap(ConcurrentDictionary<int, FrameBucket> map, long nowTicks, long staleTicks)
    {
        foreach (var kv in map)
        {
            if (nowTicks - Volatile.Read(ref kv.Value.LastSeenSwTicks) > staleTicks)
                map.TryRemove(kv.Key, out _);
        }
    }

    private void PushHistory(double fps)
    {
        lock (_fpsHistory)
        {
            _fpsHistory.Add(fps);
            if (_fpsHistory.Count > 45) _fpsHistory.RemoveAt(0);
        }
    }

    private static int GetForegroundPid()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return 0;
            GetWindowThreadProcessId(hwnd, out uint pid);
            return (int)pid;
        }
        catch { return 0; }
    }

    private string GetProcName(int pid)
    {
        if (_procNames.TryGetValue(pid, out var cached)) return cached;
        try
        {
            using var p = Process.GetProcessById(pid);
            var name = p.ProcessName;
            _procNames[pid] = name;
            return name;
        }
        catch
        {
            return $"PID {pid}";
        }
    }

    private static bool IsIgnoredShellProcess(string name)
    {
        return name.Equals("dwm", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("SearchHost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("ShellExperienceHost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("StartMenuExperienceHost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("NVIDIA Overlay", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("ApplicationFrameHost", StringComparison.OrdinalIgnoreCase) ||
               name.Equals("explorer", StringComparison.OrdinalIgnoreCase);
    }

    public List<string> GetDiagnosticLines()
    {
        var snap = Sample();
        var lines = new List<string>
        {
            "",
            "=== FPS ETW DIAGNOSTICS ===",
            $"Available: {snap.IsAvailable}",
            $"Status: {snap.StatusText}",
            $"Active: {snap.ActiveProcessName} (PID {snap.ActivePid}) via {snap.SourceName} -> {snap.Fps:F1} FPS (1% Low: {snap.OnePctLowFps:F1})"
        };
        foreach (var p in snap.ActiveProcesses.Take(10))
            lines.Add($"  PID {p.Pid,6} | {p.Name,-28} | {p.Fps,6:F1} FPS | {p.Source}");
        return lines;
    }

    public void Dispose()
    {
        _running = false;
        try { _session?.Stop(); } catch { }
        try { _session?.Dispose(); } catch { }
        _session = null;
    }
}
