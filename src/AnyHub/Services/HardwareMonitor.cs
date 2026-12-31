using System.Runtime.InteropServices;
using AnyHub.Models;

namespace AnyHub.Services;

public sealed class HardwareMonitor : IDisposable
{
    private readonly HidBusInspector _inspector = new();
    private readonly AudioService _audio = new();
    private readonly BluetoothBatteryService _bt = new();
    private readonly DriverEngine _engine;
    private readonly StateStore _store;
    private readonly PersistedState _persisted;
    private readonly object _lock = new();
    private readonly Queue<string> _diagLogs = new();
    private readonly Dictionary<string, DateTime> _chargeStarts = new();
    private readonly HashSet<string> _lowBatteryNotified = new();

    private readonly CancellationTokenSource _cts = new();
    private readonly PollSignal _refresh = new();
    private Task? _pollTask;
    private DateTime _lastTickUtc = DateTime.UtcNow;
    private DateTime _lastSaveUtc = DateTime.UtcNow;
    private int _scanCounter;
    private List<BluetoothBatteryReading> _cachedBt = new();
    private List<DiscoveredHidInterface> _cachedVendorHids = new();
    private int _cachedTotalHids;

    public Func<bool>? LocalApiRunningProvider { get; set; }
    public SystemSnapshot LatestSnapshot { get; private set; } = new();
    public PersistedState State => _persisted;
    public DriverEngine Engine => _engine;

    public event Action<SystemSnapshot>? SnapshotUpdated;
    public event Action<string, string>? AlertRaised;

    [StructLayout(LayoutKind.Sequential)]
    private struct LASTINPUTINFO { public uint cbSize; public uint dwTime; }
    [DllImport("user32.dll")] private static extern short GetKeyState(int nVirtKey);
    [DllImport("user32.dll")] private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

    public HardwareMonitor(StateStore store, DriverEngine engine)
    {
        _store = store;
        _engine = engine;
        _persisted = _store.Load();
        _engine.DriversChanged += OnDriversChanged;
        AddLog("AnyHub 通用外设中枢已就绪");
    }

    private void OnDriversChanged()
    {
        AddLog("检测到驱动目录变更，已热重载全部外置驱动");
        ForceRefresh();
    }

    public void Start()
    {
        lock (_lock) _pollTask ??= Task.Run(() => PollLoopAsync(_cts.Token));
    }

    public void ForceRefresh() => _refresh.Request(full: true);

    public void TriggerHotPlugRescan()
    {
        _ = RescanAsync(_cts.Token);
    }

    private async Task RescanAsync(CancellationToken ct)
    {
        try
        {
            _refresh.Request(full: false);
            await Task.Delay(350, ct).ConfigureAwait(false);
            _refresh.Request(full: false);
            await Task.Delay(600, ct).ConfigureAwait(false);
            ForceRefresh();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }

    public List<string>? GetAudioKeywordsForDevice(string? deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId)) return null;
        return _engine.GetProfileById(deviceId)?.AudioKeywords;
    }

    public void SetDeviceVolume(string deviceId, int percent)
    {
        var kw = GetAudioKeywordsForDevice(deviceId);
        if (_audio.SetVolume(kw, percent))
        {
            AddLog($"[{deviceId}] 音量已调整至 {percent}%");
            ForceRefresh();
        }
    }

    public void ToggleDeviceMute(string deviceId)
    {
        var dev = LatestSnapshot.Devices.FirstOrDefault(d => d.Id == deviceId);
        bool next = !(dev?.IsMuted ?? false);
        var kw = GetAudioKeywordsForDevice(deviceId);
        if (_audio.SetMute(kw, next))
        {
            AddLog($"[{deviceId}] {(next ? "已静音" : "已取消静音")}");
            ForceRefresh();
        }
    }

    public void CalibrateBattery(string deviceId, double percent)
    {
        lock (_lock)
        {
            var mem = GetOrCreateMemory(deviceId);
            mem.EstimatedPercent = Math.Clamp(percent, 0, 100);
            _store.Save(_persisted);
            AddLog($"[{deviceId}] 续航估算已校准为 {mem.EstimatedPercent:F0}%");
        }
        ForceRefresh();
    }

    public void SetRgbMode(string deviceId, bool enabled)
    {
        lock (_lock)
        {
            var mem = GetOrCreateMemory(deviceId);
            mem.RgbEnabled = enabled;
            _store.Save(_persisted);
            AddLog($"[{deviceId}] RGB 功耗模型: {(enabled ? "开启" : "关闭")}");
        }
        ForceRefresh();
    }

    public void SetManualCharging(string deviceId, bool charging)
    {
        lock (_lock)
        {
            var mem = GetOrCreateMemory(deviceId);
            mem.ManualCharging = charging;
            if (charging) _chargeStarts[deviceId] = DateTime.UtcNow;
            else _chargeStarts.Remove(deviceId);
            _store.Save(_persisted);
            AddLog($"[{deviceId}] 手动充电计时: {(charging ? "已开始" : "已停止")}");
        }
        ForceRefresh();
    }

    public void SetTheme(string theme)
    {
        if (theme is not ("minimal" or "minimal-dark" or "liquid-glass")) return;
        lock (_lock)
        {
            _persisted.Settings.Theme = theme;
            _store.Save(_persisted);
            AddLog($"外观风格已切换为: {theme}");
        }
        ForceRefresh();
    }

    public void SetAutoStart(bool enabled)
    {
        lock (_lock)
        {
            _store.SetAutoStart(enabled);
            _persisted.Settings.AutoStart = _store.IsAutoStartEnabled();
            _store.Save(_persisted);
        }
        ForceRefresh();
    }

    public void UpdateSettings(
        bool? startupAnimation = null,
        int? pollIntervalMs = null,
        bool? lowBatteryAlertEnabled = null,
        int? lowBatteryAlertPercent = null,
        bool? closeToTray = null,
        bool? alwaysOnTop = null,
        bool? miniHudVisible = null)
    {
        lock (_lock)
        {
            if (startupAnimation.HasValue) _persisted.Settings.StartupAnimation = startupAnimation.Value;
            if (pollIntervalMs.HasValue) _persisted.Settings.PollIntervalMs = Math.Clamp(pollIntervalMs.Value, 400, 5000);
            if (lowBatteryAlertEnabled.HasValue) _persisted.Settings.LowBatteryAlertEnabled = lowBatteryAlertEnabled.Value;
            if (lowBatteryAlertPercent.HasValue) _persisted.Settings.LowBatteryAlertPercent = Math.Clamp(lowBatteryAlertPercent.Value, 5, 50);
            if (closeToTray.HasValue) _persisted.Settings.CloseToTray = closeToTray.Value;
            if (alwaysOnTop.HasValue) _persisted.Settings.AlwaysOnTop = alwaysOnTop.Value;
            if (miniHudVisible.HasValue) _persisted.Settings.MiniHudVisible = miniHudVisible.Value;
            _store.Save(_persisted);
        }
        ForceRefresh();
    }

    public void UpdateWindowSize(double width, double height)
    {
        lock (_lock)
        {
            if (width >= 900 && height >= 580)
            {
                _persisted.Settings.WindowWidth = Math.Round(width);
                _persisted.Settings.WindowHeight = Math.Round(height);
                _store.Save(_persisted);
            }
        }
    }

    public void UpdateMiniPosition(double left, double top)
    {
        lock (_lock)
        {
            _persisted.Settings.MiniHudLeft = left;
            _persisted.Settings.MiniHudTop = top;
            _store.Save(_persisted);
        }
    }

    public string BuildAiReverseEngineeringReport()
    {
        AddLog("已导出全机 HID 接口 AI 逆向报告");
        return _inspector.BuildAiReverseEngineeringReport(_engine.DriversDirectory);
    }

    private DeviceRuntimeMemory GetOrCreateMemory(string deviceId)
    {
        if (!_persisted.DeviceMemories.TryGetValue(deviceId, out var mem))
        {
            mem = new DeviceRuntimeMemory();
            _persisted.DeviceMemories[deviceId] = mem;
        }
        return mem;
    }

    private async Task PollLoopAsync(CancellationToken ct)
    {
        bool full = true;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var snapshot = PollOnce(full);
                if (!ct.IsCancellationRequested) SnapshotUpdated?.Invoke(snapshot);
            }
            catch (Exception ex) { AddLog($"轮询异常: {ex.Message}"); }

            int delay = Math.Clamp(_persisted.Settings.PollIntervalMs, 400, 5000);
            try { full = await _refresh.WaitAsync(delay, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private SystemSnapshot PollOnce(bool forceFullScan)
    {
        var now = DateTime.UtcNow;
        double deltaHours = Math.Clamp((now - _lastTickUtc).TotalHours, 0, 0.2);
        _lastTickUtc = now;

        if (forceFullScan || _scanCounter % 5 == 0)
            _cachedBt = _bt.GetConnectedBluetoothBatteries();

        if (forceFullScan || _scanCounter % 12 == 0)
        {
            var allHids = _inspector.DiscoverAll();
            _cachedTotalHids = allHids.Count;
            _cachedVendorHids = allHids
                .Where(x => x.UsagePageHex.StartsWith("0xFF", StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        _scanCounter++;

        int idleSec = GetIdleSeconds();
        bool userActive = idleSec < 180;
        bool caps = (GetKeyState(0x14) & 1) != 0;
        bool num = (GetKeyState(0x90) & 1) != 0;
        bool scr = (GetKeyState(0x91) & 1) != 0;

        lock (_lock)
        {
            _cts.Token.ThrowIfCancellationRequested();
            var devices = _engine.PollAllDevices(
                _cachedBt, _audio, _persisted.DeviceMemories, _chargeStarts,
                deltaHours, userActive, caps, num, scr, idleSec);

            // Low-battery alerts for any device reporting real battery
            if (_persisted.Settings.LowBatteryAlertEnabled)
            {
                int threshold = _persisted.Settings.LowBatteryAlertPercent;
                foreach (var d in devices)
                {
                    if (d.BatteryPercent.HasValue && d.ChargingState == "discharging")
                    {
                        if (d.BatteryPercent.Value <= threshold && !_lowBatteryNotified.Contains(d.Id))
                        {
                            _lowBatteryNotified.Add(d.Id);
                            AlertRaised?.Invoke($"{d.Name} 电量偏低", $"当前剩余电量 {d.BatteryPercent.Value}%，建议及时充电。");
                        }
                        else if (d.BatteryPercent.Value > threshold + 5)
                        {
                            _lowBatteryNotified.Remove(d.Id);
                        }
                    }
                    else
                    {
                        _lowBatteryNotified.Remove(d.Id);
                    }
                }
            }

            if ((now - _lastSaveUtc).TotalSeconds >= 45)
            {
                _lastSaveUtc = now;
                _store.Save(_persisted);
            }

            var snap = new SystemSnapshot
            {
                Timestamp = DateTime.Now.ToString("HH:mm:ss"),
                TotalCount = devices.Count,
                OnlineCount = devices.Count(d => d.Connected),
                Devices = devices,
                Settings = _persisted.Settings,
                VendorHidDevices = _cachedVendorHids,
                TotalHidCount = _cachedTotalHids,
                LocalApiRunning = LocalApiRunningProvider?.Invoke() ?? false,
                LocalApiUrl = $"http://127.0.0.1:{LocalApiServer.DefaultPort}",
                DriversDirectory = _engine.DriversDirectory,
                ExePath = AgentConfigGenerator.GetExePath(),
                AntigravityConnected = AgentConfigGenerator.IsAntigravityInstalled(),
                CodexConnected = AgentConfigGenerator.IsCodexInstalled(),
                Diagnostics = _diagLogs.ToList()
            };

            LatestSnapshot = snap;
            return snap;
        }
    }

    private void AddLog(string message)
    {
        lock (_lock)
        {
            string entry = $"[{DateTime.Now:HH:mm:ss}] {message}";
            if (_diagLogs.Count > 0 && _diagLogs.Last() == entry) return;
            _diagLogs.Enqueue(entry);
            while (_diagLogs.Count > 40) _diagLogs.Dequeue();
        }
    }

    private static int GetIdleSeconds()
    {
        var lii = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
        if (!GetLastInputInfo(ref lii)) return 0;
        return (int)(unchecked((uint)Environment.TickCount - lii.dwTime) / 1000);
    }

    public void Dispose()
    {
        _engine.DriversChanged -= OnDriversChanged;
        _cts.Cancel();
        lock (_lock) _store.Save(_persisted);
    }
}

// A burst needs at most one follow-up poll. A quick request must never downgrade a full scan.
internal sealed class PollSignal
{
    private readonly SemaphoreSlim _pending = new(0, 1);
    private readonly object _gate = new();
    private bool _full;

    internal void Request(bool full)
    {
        lock (_gate)
        {
            _full |= full;
            if (_pending.CurrentCount == 0) _pending.Release();
        }
    }

    internal async Task<bool> WaitAsync(int delay, CancellationToken ct)
    {
        if (!await _pending.WaitAsync(delay, ct).ConfigureAwait(false)) return false;
        lock (_gate)
        {
            bool full = _full;
            _full = false;
            return full;
        }
    }
}
