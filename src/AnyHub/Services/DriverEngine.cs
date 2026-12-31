using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using AnyHub.Models;

namespace AnyHub.Services;

/// <summary>
/// Universal hot-reloadable peripheral driver engine.
/// Loads all declarative JSON profiles from %LOCALAPPDATA%\AnyHub\drivers\*.json and polls HID / Bluetooth / CoreAudio.
/// Zero hardcoded personal devices live in the open-source shell!
/// </summary>
public sealed class DriverEngine : IDisposable
{
    private readonly string _driversDir;
    private readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly object _lock = new();
    private List<(DriverProfile Profile, string FilePath)> _loaded = new();
    private readonly FileSystemWatcher? _watcher;
    private readonly System.Threading.Timer? _reloadTimer;
    private readonly object _files = new();
    private bool _disposed;
    private int _sequence;
    private byte NextSequence() => (byte)((uint)(Interlocked.Increment(ref _sequence) - 1) % 255 + 1);

    public string DriversDirectory => _driversDir;
    public event Action? DriversChanged;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage; public ushort UsagePage;
        public ushort InputReportByteLength; public ushort OutputReportByteLength; public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes; public ushort NumberInputButtonCaps; public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices; public ushort NumberOutputButtonCaps; public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices; public ushort NumberFeatureButtonCaps; public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OVERLAPPED { public IntPtr Internal; public IntPtr InternalHigh; public int Offset; public int OffsetHigh; public IntPtr hEvent; }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid g);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetFeature(IntPtr h, byte[] b, int l);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_SetFeature(IntPtr h, byte[] b, int l);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr p);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_FreePreparsedData(IntPtr p);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr p, out HIDP_CAPS c);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, int f);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr s, IntPtr d, ref Guid g, int i, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr s, ref SP_DEVICE_INTERFACE_DATA data, IntPtr b, int sz, out int req, IntPtr d);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr s);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateFile(string n, uint a, uint sh, IntPtr sa, uint dp, uint fl, IntPtr t);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool WriteFile(IntPtr h, byte* b, uint len, out uint written, OVERLAPPED* ov);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool ReadFile(IntPtr h, byte* b, uint len, out uint read, OVERLAPPED* ov);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr CreateEvent(IntPtr sa, bool manual, bool init, string? name);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool GetOverlappedResult(IntPtr h, OVERLAPPED* ov, out uint transferred, bool wait);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern unsafe bool CancelIoEx(IntPtr h, OVERLAPPED* ov);

    public DriverEngine(bool enableWatcher = true)
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnyHub", "drivers"), enableWatcher) { }

    internal DriverEngine(string directory, bool enableWatcher)
    {
        _driversDir = directory;
        Directory.CreateDirectory(_driversDir);
        EnsureSchemaReadme();
        if (enableWatcher)
        {
            _reloadTimer = new System.Threading.Timer(_ =>
            {
                try
                {
                    ReloadAll();
                    DriversChanged?.Invoke();
                }
                catch (Exception ex) { System.Diagnostics.Trace.TraceError(ex.ToString()); }
            });
            _watcher = new FileSystemWatcher(_driversDir, "*.json")
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.CreationTime
            };
            _watcher.Created += OnFileChanged;
            _watcher.Changed += OnFileChanged;
            _watcher.Deleted += OnFileChanged;
            _watcher.Renamed += OnFileChanged;
            _watcher.EnableRaisingEvents = true;
        }
        ReloadAll();
    }

    private void OnFileChanged(object sender, FileSystemEventArgs e)
    {
        lock (_files)
        {
            if (!_disposed) _reloadTimer?.Change(180, Timeout.Infinite);
        }
    }

    private void EnsureSchemaReadme()
    {
        string guidePath = Path.Combine(_driversDir, "_SCHEMA.md");
        if (File.Exists(guidePath)) return;
        try
        {
            File.WriteAllText(guidePath, """
# AnyHub External JSON Driver Directory

Drop any `<device-id>.json` driver file here (or let your AI Agent call `anyhub_install_driver` via MCP / HTTP) and AnyHub will hot-reload it immediately.

Supported `category`: `"mouse"` | `"keyboard"` | `"headset"` | `"gamepad"` | `"other"`
Supported `protocol`: `"hid-feature-poll"` | `"hid-io-poll"` | `"presence-only"`
""");
        }
        catch { }
    }

    private static string? Validate(DriverProfile p)
    {
        if (string.IsNullOrWhiteSpace(p.Id) || string.IsNullOrWhiteSpace(p.Name))
            return "驱动 id 和 name 不能为空";
        if (p.Vid == null || p.WiredPids == null || p.DonglePids == null ||
            p.BluetoothKeywords == null || p.AudioKeywords == null ||
            p.ChargingValues == null || p.FullValues == null)
            return "驱动字段不能为 null";
        if (p.WiredPids.Concat(p.DonglePids).Concat(p.BluetoothKeywords).Concat(p.AudioKeywords)
            .Any(string.IsNullOrWhiteSpace)) return "PID 和匹配关键词不能为空";
        if (p.ReportLength is < 1 or > ushort.MaxValue || p.VerifyOffset < 0 ||
            p.VerifyOffset >= p.ReportLength) return "无效的报文长度或校验位置";
        if (p.VerifyOffset.HasValue && !string.IsNullOrWhiteSpace(p.VerifyByteHex) &&
            !byte.TryParse(p.VerifyByteHex.Replace("0x", "", StringComparison.OrdinalIgnoreCase),
                NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)) return "无效的校验字节";
        return null;
    }

    public void ReloadAll()
    {
        lock (_files) LoadFiles();
    }

    private void LoadFiles()
    {
        var list = new List<(DriverProfile, string)>();
        foreach (string file in Directory.GetFiles(_driversDir, "*.json").OrderBy(x => x))
        {
            try
            {
                using var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream, Encoding.UTF8);
                string json = reader.ReadToEnd();
                var profile = JsonSerializer.Deserialize<DriverProfile>(json, _jsonOpts);
                if (profile == null) continue;
                if (Validate(profile) is string error)
                    System.Diagnostics.Trace.TraceWarning($"{file}: {error}");
                else list.Add((profile, file));
            }
            catch (Exception ex) { System.Diagnostics.Trace.TraceWarning($"{file}: {ex.Message}"); }
        }
        lock (_lock) _loaded = list;
    }

    public List<DriverProfile> GetProfiles()
    {
        lock (_lock) return _loaded.Select(x => x.Profile).ToList();
    }

    public DriverProfile? GetProfileById(string id)
    {
        lock (_lock) return _loaded.FirstOrDefault(x => x.Profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).Profile;
    }

    public (bool ok, string message, string filePath) InstallProfile(DriverProfile profile)
    {
        if (Validate(profile) is string error) return (false, error, string.Empty);

        string safeId = new string(profile.Id.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_').ToArray());
        if (string.IsNullOrWhiteSpace(safeId)) return (false, "驱动 id 只能包含字母、数字、- 和 _", string.Empty);

        profile.Id = safeId;
        string targetPath;
        lock (_files)
        {
            LoadFiles();
            targetPath = _loaded.FirstOrDefault(x => x.Profile.Id.Equals(safeId, StringComparison.OrdinalIgnoreCase)).FilePath
                ?? Path.Combine(_driversDir, safeId + ".json");
            if (_loaded.Any(x => x.FilePath.Equals(targetPath, StringComparison.OrdinalIgnoreCase)
                && !x.Profile.Id.Equals(safeId, StringComparison.OrdinalIgnoreCase)))
                return (false, "文件已被其他驱动使用", string.Empty);
            AtomicFile.Write(targetPath, JsonSerializer.Serialize(profile, _jsonOpts));
            LoadFiles();
        }
        DriversChanged?.Invoke();
        return (true, $"已安装并热加载驱动 '{profile.Name}' ({Path.GetFileName(targetPath)})", targetPath);
    }

    public bool RemoveProfile(string id)
    {
        lock (_files)
        {
            LoadFiles();
            var matches = _loaded.Where(x => x.Profile.Id.Equals(id, StringComparison.OrdinalIgnoreCase)).ToList();
            if (matches.Count != 1) return false;
            File.Delete(matches[0].FilePath);
            LoadFiles();
        }
        DriversChanged?.Invoke();
        return true;
    }

    public List<ManagedDeviceState> PollAllDevices(
        List<BluetoothBatteryReading> btReadings,
        AudioService audioService,
        Dictionary<string, DeviceRuntimeMemory> memories,
        Dictionary<string, DateTime> chargeStarts,
        double deltaHours,
        bool userActive,
        bool capsLock,
        bool numLock,
        bool scrollLock,
        int idleSeconds)
    {
        List<(DriverProfile Profile, string FilePath)> snapshot;
        lock (_lock) snapshot = _loaded.ToList();
        if (snapshot.Count == 0) return new();

        var allPaths = EnumerateHidPaths();
        var results = new List<ManagedDeviceState>();
        var now = DateTime.UtcNow;

        foreach (var (p, file) in snapshot)
        {
            try { results.Add(PollDevice(p, file)); }
            catch (Exception ex)
            {
                System.Diagnostics.Trace.TraceWarning($"{file}: {ex}");
                results.Add(new ManagedDeviceState
                {
                    Id = p.Id, Name = p.Name, Category = p.Category,
                    SourceFile = Path.GetFileName(file), PollStatus = $"轮询失败: {ex.Message}"
                });
            }
        }
        return results;

        ManagedDeviceState PollDevice(DriverProfile p, string file)
        {
            if (!memories.TryGetValue(p.Id, out var mem))
            {
                mem = new DeviceRuntimeMemory
                {
                    EstimatedPercent = 100.0,
                    RgbEnabled = p.Category == "keyboard",
                    ManualCharging = false
                };
                memories[p.Id] = mem;
            }

            var st = new ManagedDeviceState
            {
                Id = p.Id,
                Name = p.Name,
                Category = p.Category,
                Protocol = p.Protocol,
                VidPid = $"{p.Vid}:{string.Join("/", p.WiredPids.Concat(p.DonglePids).Distinct())}",
                SourceFile = Path.GetFileName(file),
                Author = p.Author,
                Notes = p.Notes,
                BatteryByteIndex = p.BatteryByte,
                ChargingByteIndex = p.ChargingByte,
                AudioKeywords = p.AudioKeywords,
                CapsLock = capsLock,
                NumLock = numLock,
                ScrollLock = scrollLock,
                IdleSeconds = idleSeconds
            };

            string vidNeedle = $"vid_{p.Vid.Trim().ToLowerInvariant()}";
            bool anyWired = p.WiredPids.Any(pid => allPaths.Any(x => x.ToLowerInvariant().Contains($"{vidNeedle}&pid_{pid.ToLowerInvariant()}")));
            bool anyDongle = p.DonglePids.Any(pid => allPaths.Any(x => x.ToLowerInvariant().Contains($"{vidNeedle}&pid_{pid.ToLowerInvariant()}")));

            var btMatch = p.BluetoothKeywords.Count > 0
                ? btReadings.FirstOrDefault(b => p.BluetoothKeywords.Any(kw => b.DeviceName.Contains(kw, StringComparison.OrdinalIgnoreCase)))
                : null;

            AudioEndpointInfo? audioInfo = null;
            if (p.AudioKeywords.Count > 0)
            {
                audioInfo = audioService.GetAudioInfo(p.AudioKeywords);
                st.HasAudio = true;
                st.VolumePercent = audioInfo.VolumePercent;
                st.IsMuted = audioInfo.IsMuted;
                st.AudioPeak = audioInfo.PeakLevel;
                st.IsDefaultAudio = audioInfo.IsDefaultPlayback;
                st.AudioEndpointName = audioInfo.EndpointName;
            }

            st.WiredConnected = anyWired;
            st.DongleConnected = anyDongle;
            st.BluetoothConnected = btMatch != null;
            st.Connected = anyWired || anyDongle || btMatch != null || (audioInfo?.Found == true);

            st.Transport = (anyWired, anyDongle, btMatch != null) switch
            {
                (true, true, _) => "dual",
                (true, false, _) => "wired",
                (false, _, true) => "bluetooth",
                (false, true, false) => "2.4g",
                _ => (audioInfo?.Found == true) ? "2.4g" : "offline"
            };

            // 1) Try direct HID battery poll (prefer wired interface first, fall back to 2.4G dongle)
            string? wiredPollPath = FindMatchingInterface(allPaths, vidNeedle, p.WiredPids, p.UsagePage, p.Usage);
            string? donglePollPath = FindMatchingInterface(allPaths, vidNeedle, p.DonglePids, p.UsagePage, p.Usage);

            bool gotHidBattery = false;
            if (p.Protocol != "presence-only" && !string.IsNullOrWhiteSpace(p.QueryHex))
            {
                foreach (var (pollPath, label) in new[] { (wiredPollPath, "WIRED"), (donglePollPath, "2.4G") })
                {
                    if (pollPath == null) continue;
                    var probe = p.Protocol == "hid-io-poll"
                        ? ProbeIoOnPath(pollPath, p.QueryHex, p.ReportLength, Math.Max(150, p.ResponseDelayMs))
                        : ProbeFeatureOnPath(pollPath, p.QueryHex, p.ReportLength, p.ResponseDelayMs, p.HandshakeHex);

                    if (!probe.Success || probe.ReceivedLength <= 0) continue;

                    st.RawHex = probe.ReceivedHex;
                    byte[] raw = ParseHexBytes(probe.ReceivedHex, probe.ReceivedLength);

                    bool headerOk = true;
                    if (p.VerifyOffset.HasValue && !string.IsNullOrWhiteSpace(p.VerifyByteHex) && p.VerifyOffset.Value < raw.Length)
                    {
                        byte expected = byte.Parse(p.VerifyByteHex.Replace("0x", "", StringComparison.OrdinalIgnoreCase), NumberStyles.HexNumber);
                        headerOk = raw[p.VerifyOffset.Value] == expected;
                    }
                    if (!headerOk) continue;

                    if (p.ModelAsciiOffset >= 0 && p.ModelAsciiLen > 0 && p.ModelAsciiOffset + p.ModelAsciiLen <= raw.Length)
                    {
                        string model = Encoding.ASCII.GetString(raw, p.ModelAsciiOffset, p.ModelAsciiLen).Trim('\0', ' ');
                        if (!string.IsNullOrWhiteSpace(model)) st.ModelId = model;
                    }
                    if (p.RfAddrOffset >= 0 && p.RfAddrOffset + 4 <= raw.Length)
                    {
                        st.RfAddress = $"{raw[p.RfAddrOffset]:X2}:{raw[p.RfAddrOffset + 1]:X2}:{raw[p.RfAddrOffset + 2]:X2}:{raw[p.RfAddrOffset + 3]:X2}";
                    }
                    if (p.BatteryByte >= 0 && p.BatteryByte < raw.Length)
                    {
                        int val = (int)Math.Round(raw[p.BatteryByte] * p.BatteryScale);
                        if (val >= 1 && val <= 100)
                        {
                            st.BatteryPercent = val;
                            st.BatterySource = "hid-hardware";
                            gotHidBattery = true;
                        }
                    }
                    if (p.ChargingByte >= 0 && p.ChargingByte < raw.Length)
                    {
                        int cv = raw[p.ChargingByte];
                        st.ChargingState = p.FullValues.Contains(cv) ? "full"
                            : p.ChargingValues.Contains(cv) ? "charging"
                            : "discharging";
                        st.IsCharging = st.ChargingState is "charging" or "full";
                    }

                    st.PollStatus = gotHidBattery
                        ? $"HID {p.Protocol} 实时直读 ({label})"
                        : "已连接，等待唤醒响应";
                    if (gotHidBattery) break;
                }
            }

            // 2) Bluetooth OS Battery fallback
            if (!gotHidBattery && btMatch != null)
            {
                st.BatteryPercent = btMatch.BatteryPercent;
                st.BatterySource = "bluetooth-os";
                mem.EstimatedPercent = btMatch.BatteryPercent;
                st.PollStatus = $"蓝牙直读 ({btMatch.DeviceName})";
            }

            // 3) Wired auto-charging + endurance tracking model (for non-reporting 2.4G firmware)
            ApplyChargingFallback(st, p, mem);

            if (p.Endurance != null)
            {
                st.HasEnduranceModel = true;
                st.BatteryMah = p.Endurance.BatteryMah;
                st.RgbEnabled = mem.RgbEnabled;
                st.HoursRgbOn = p.Endurance.HoursRgbOn;
                st.HoursRgbOff = p.Endurance.HoursRgbOff;

                if (st.IsCharging)
                {
                    if (!chargeStarts.ContainsKey(p.Id)) chargeStarts[p.Id] = now;
                    st.ChargingMinutes = (now - chargeStarts[p.Id]).TotalMinutes;
                    double chargeHrs = Math.Max(0.5, p.Endurance.ChargeHours);
                    mem.EstimatedPercent = Math.Min(100.0, mem.EstimatedPercent + (deltaHours / chargeHrs) * 100.0);
                }
                else
                {
                    chargeStarts.Remove(p.Id);
                    st.ChargingMinutes = 0;
                    bool activeNow = userActive || (audioInfo?.PeakLevel > 0.002);
                    if (st.Connected && activeNow)
                    {
                        double fullHrs = Math.Max(1.0, mem.RgbEnabled ? p.Endurance.HoursRgbOn : p.Endurance.HoursRgbOff);
                        mem.EstimatedPercent = Math.Max(0.0, mem.EstimatedPercent - (deltaHours / fullHrs) * 100.0);
                    }
                }

                double modelFullHrs = mem.RgbEnabled ? p.Endurance.HoursRgbOn : p.Endurance.HoursRgbOff;
                st.EstimatedPercent = Math.Round(mem.EstimatedPercent, 1);
                st.EstimatedRemainingHours = Math.Round((st.EstimatedPercent / 100.0) * modelFullHrs, 1);

                if (st.BatterySource == "none" && st.Connected)
                    st.BatterySource = "estimated";
            }
            else if (st.IsCharging)
            {
                if (!chargeStarts.ContainsKey(p.Id)) chargeStarts[p.Id] = now;
                st.ChargingMinutes = (now - chargeStarts[p.Id]).TotalMinutes;
            }
            else
            {
                chargeStarts.Remove(p.Id);
            }

            if (string.IsNullOrEmpty(st.PollStatus))
            {
                st.PollStatus = !st.Connected ? "设备未连接"
                    : anyWired ? "USB 有线已连接"
                    : anyDongle ? "2.4G 接收器在线"
                    : "已连接";
            }

            return st;
        }
    }

    internal static void ApplyChargingFallback(ManagedDeviceState st, DriverProfile p, DeviceRuntimeMemory mem)
    {
        st.ManualCharging = mem.ManualCharging;
        if (st.ChargingState != "unknown") return;
        st.IsCharging = (p.WiredAutoCharge && st.WiredConnected) || mem.ManualCharging;
        st.ChargingState = st.IsCharging ? "charging" : (st.Connected ? "discharging" : "unknown");
    }

    public HidProbeResult ProbeFeature(string vid, string pid, string usagePage, string usage, string queryHex, int reportLen = 33, int delayMs = 30, string? handshakeHex = null)
    {
        var paths = EnumerateHidPaths();
        string? path = FindMatchingInterface(paths, $"vid_{vid.Trim().ToLowerInvariant()}", [pid.Trim()], usagePage, usage);
        if (path == null)
            return new HidProbeResult { Success = false, Message = $"未找到匹配的 HID 接口: VID={vid} PID={pid} UP={usagePage} U={usage}" };
        return ProbeFeatureOnPath(path, queryHex, reportLen, delayMs, handshakeHex);
    }

    public HidProbeResult ProbeIo(string vid, string pid, string usagePage, string usage, string queryHex, int reportLen = 65, int timeoutMs = 350)
    {
        var paths = EnumerateHidPaths();
        string? path = FindMatchingInterface(paths, $"vid_{vid.Trim().ToLowerInvariant()}", [pid.Trim()], usagePage, usage);
        if (path == null)
            return new HidProbeResult { Success = false, Message = $"未找到匹配的 HID 接口: VID={vid} PID={pid} UP={usagePage} U={usage}" };
        return ProbeIoOnPath(path, queryHex, reportLen, timeoutMs);
    }

    private HidProbeResult ProbeFeatureOnPath(string path, string queryHex, int reportLen, int delayMs, string? handshakeHex)
    {
        if (reportLen is < 1 or > ushort.MaxValue)
            return new HidProbeResult { Success = false, Message = "无效的 HID 报文长度" };
        IntPtr h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (h == new IntPtr(-1))
            return new HidProbeResult { Success = false, InterfacePath = path, Message = $"无法打开接口 (Win32 err={Marshal.GetLastWin32Error()})" };

        try
        {
            byte seq = NextSequence();

            if (!string.IsNullOrWhiteSpace(handshakeHex))
            {
                byte[] hs = BuildPacket(handshakeHex, reportLen, seq);
                HidD_SetFeature(h, hs, hs.Length);
                Thread.Sleep(20);
            }

            byte[] cmd = BuildPacket(queryHex, reportLen, seq);
            if (!HidD_SetFeature(h, cmd, cmd.Length))
                return new HidProbeResult { Success = false, InterfacePath = path, SentHex = ToHex(cmd), Message = $"HidD_SetFeature 失败 (err={Marshal.GetLastWin32Error()})" };

            if (delayMs > 0) Thread.Sleep(Math.Clamp(delayMs, 5, 500));

            byte[] resp = new byte[reportLen];
            resp[0] = cmd[0];
            if (!HidD_GetFeature(h, resp, resp.Length))
                return new HidProbeResult { Success = false, InterfacePath = path, SentHex = ToHex(cmd), Message = $"HidD_GetFeature 失败 (err={Marshal.GetLastWin32Error()})" };

            return BuildSuccessProbe(path, cmd, resp, resp.Length);
        }
        finally { CloseHandle(h); }
    }

    private HidProbeResult ProbeIoOnPath(string path, string queryHex, int reportLen, int timeoutMs)
    {
        if (reportLen is < 1 or > ushort.MaxValue)
            return new HidProbeResult { Success = false, Message = "无效的 HID 报文长度" };
        IntPtr h = CreateFile(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x40000000, IntPtr.Zero);
        if (h == new IntPtr(-1))
            return new HidProbeResult { Success = false, InterfacePath = path, Message = $"无法打开接口 (Win32 err={Marshal.GetLastWin32Error()})" };

        try
        {
            byte seq = NextSequence();
            byte[] cmd = BuildPacket(queryHex, reportLen, seq);

            if (!Transfer(h, cmd, true, 300, out uint written) || written != cmd.Length)
                return new HidProbeResult { Success = false, InterfacePath = path, SentHex = ToHex(cmd), Message = $"HID 写入失败或超时 ({written}/{cmd.Length}B)" };

            byte[] resp = new byte[reportLen];
            int timeout = Math.Clamp(timeoutMs, 100, 1500);
            if (!Transfer(h, resp, false, timeout, out uint read) || read == 0)
                return new HidProbeResult { Success = false, InterfacePath = path, SentHex = ToHex(cmd), Message = $"已写入 {written}B，读取失败或超时 ({timeout}ms)" };

            return BuildSuccessProbe(path, cmd, resp, (int)read);
        }
        finally { CloseHandle(h); }
    }

    internal static unsafe bool Transfer(IntPtr h, byte[] buffer, bool write, int timeoutMs, out uint count)
    {
        count = 0;
        var ov = new OVERLAPPED { hEvent = CreateEvent(IntPtr.Zero, true, false, null) };
        if (ov.hEvent == IntPtr.Zero) return false;
        try
        {
            fixed (byte* data = buffer)
            {
                bool done = write
                    ? WriteFile(h, data, (uint)buffer.Length, out count, &ov)
                    : ReadFile(h, data, (uint)buffer.Length, out count, &ov);
                const int ErrorIoPending = 997;
                if (!done && Marshal.GetLastWin32Error() != ErrorIoPending) return false;

                bool timedOut = !done && WaitForSingleObject(ov.hEvent, (uint)timeoutMs) != 0;
                if (timedOut) CancelIoEx(h, &ov);
                // Cancellation only requests completion. Keep the event, stack OVERLAPPED
                // and pinned buffer alive until the kernel has finished using all three.
                return GetOverlappedResult(h, &ov, out count, true) && !timedOut;
            }
        }
        finally { CloseHandle(ov.hEvent); }
    }

    private static HidProbeResult BuildSuccessProbe(string path, byte[] sent, byte[] resp, int len)
    {
        var res = new HidProbeResult
        {
            Success = true,
            Message = $"成功收到 {len} 字节报文",
            InterfacePath = path,
            SentHex = ToHex(sent),
            ReceivedHex = BitConverter.ToString(resp, 0, len).Replace("-", " "),
            ReceivedLength = len,
            AsciiPreview = new string(resp.Take(len).Select(b => b >= 32 && b <= 126 ? (char)b : '.').ToArray())
        };
        for (int i = 0; i < len; i++)
            if (resp[i] >= 1 && resp[i] <= 100)
                res.CandidateBytes[$"byte[{i}]"] = $"0x{resp[i]:X2} ({resp[i]}%)";
        return res;
    }

    private static byte[] BuildPacket(string hexTemplate, int length, byte seq) =>
        ParseHexBytes(hexTemplate.Replace("{seq}", $"{seq:X2}", StringComparison.OrdinalIgnoreCase), length);

    private static byte[] ParseHexBytes(string hex, int length)
    {
        byte[] buf = new byte[Math.Max(1, length)];
        var tokens = hex.Split([' ', ',', '-', ':', '\t'], StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < tokens.Length && i < buf.Length; i++)
        {
            string t = tokens[i].StartsWith("0x", StringComparison.OrdinalIgnoreCase) ? tokens[i][2..] : tokens[i];
            if (byte.TryParse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out byte b)) buf[i] = b;
        }
        return buf;
    }

    private static string ToHex(byte[] b) => BitConverter.ToString(b).Replace("-", " ");

    private static List<string> EnumerateHidPaths()
    {
        var paths = new List<string>();
        HidD_GetHidGuid(out var g);
        IntPtr set = SetupDiGetClassDevs(ref g, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return paths;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref g, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                if (req <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buf, req, out _, IntPtr.Zero))
                    {
                        string? p = Marshal.PtrToStringUni(IntPtr.Add(buf, 4));
                        if (!string.IsNullOrEmpty(p)) paths.Add(p);
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return paths;
    }

    private static string? FindMatchingInterface(List<string> paths, string vidNeedle, List<string> pids, string usagePageHex, string usageHex)
    {
        ushort targetUp = ParseHexU16(usagePageHex);
        ushort targetU = ParseHexU16(usageHex);

        foreach (string pid in pids)
        {
            string needle = $"{vidNeedle}&pid_{pid.Trim().ToLowerInvariant()}";
            foreach (string path in paths)
            {
                if (!path.ToLowerInvariant().Contains(needle)) continue;
                IntPtr h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                if (h == new IntPtr(-1)) continue;
                try
                {
                    if (HidD_GetPreparsedData(h, out IntPtr ppd))
                    {
                        try
                        {
                            HidP_GetCaps(ppd, out HIDP_CAPS caps);
                            bool upMatch = targetUp == 0 || caps.UsagePage == targetUp;
                            bool uMatch = targetU == 0 || caps.Usage == targetU;
                            if (upMatch && uMatch) return path;
                        }
                        finally { HidD_FreePreparsedData(ppd); }
                    }
                }
                finally { CloseHandle(h); }
            }
        }
        return null;
    }

    private static ushort ParseHexU16(string s)
    {
        if (string.IsNullOrWhiteSpace(s)) return 0;
        string clean = s.Trim();
        if (clean.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) clean = clean[2..];
        return ushort.TryParse(clean, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ushort v) ? v : (ushort)0;
    }

    public void Dispose()
    {
        lock (_files) _disposed = true;
        _watcher?.Dispose();
        _reloadTimer?.Dispose();
    }
}
