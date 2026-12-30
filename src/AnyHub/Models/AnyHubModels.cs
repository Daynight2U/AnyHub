using System.Text.Json.Serialization;
using AnyHub.Services;

namespace AnyHub.Models;

/// <summary>
/// Declarative external peripheral driver profile stored as %LOCALAPPDATA%\AnyHub\drivers\<id>.json.
/// AnyHub ships as a pure device-agnostic open-source shell; users connect their AI Agent
/// (Antigravity, Claude Code, Codex CLI, WorkBuddy, DeepSeek, etc.) to probe USB/HID and drop JSON drivers here.
/// </summary>
public sealed class DriverProfile
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("category")]
    public string Category { get; set; } = "mouse"; // mouse | keyboard | headset | gamepad | other

    [JsonPropertyName("protocol")]
    public string Protocol { get; set; } = "hid-feature-poll"; // hid-feature-poll | hid-io-poll | presence-only

    [JsonPropertyName("vid")]
    public string Vid { get; set; } = string.Empty; // 4-hex e.g. "046D"

    [JsonPropertyName("wiredPids")]
    public List<string> WiredPids { get; set; } = new();

    [JsonPropertyName("donglePids")]
    public List<string> DonglePids { get; set; } = new();

    [JsonPropertyName("usagePage")]
    public string UsagePage { get; set; } = "FF00";

    [JsonPropertyName("usage")]
    public string Usage { get; set; } = "0001";

    [JsonPropertyName("reportLength")]
    public int ReportLength { get; set; } = 33;

    [JsonPropertyName("handshakeHex")]
    public string? HandshakeHex { get; set; }

    [JsonPropertyName("queryHex")]
    public string? QueryHex { get; set; } // e.g. "0C 01 20 00 {seq}"

    [JsonPropertyName("responseDelayMs")]
    public int ResponseDelayMs { get; set; } = 30;

    [JsonPropertyName("verifyOffset")]
    public int? VerifyOffset { get; set; }

    [JsonPropertyName("verifyByteHex")]
    public string? VerifyByteHex { get; set; }

    [JsonPropertyName("batteryByte")]
    public int BatteryByte { get; set; } = -1;

    [JsonPropertyName("batteryScale")]
    public double BatteryScale { get; set; } = 1.0;

    [JsonPropertyName("chargingByte")]
    public int ChargingByte { get; set; } = -1;

    [JsonPropertyName("chargingValues")]
    public List<int> ChargingValues { get; set; } = [1];

    [JsonPropertyName("fullValues")]
    public List<int> FullValues { get; set; } = [2, 3];

    [JsonPropertyName("modelAsciiOffset")]
    public int ModelAsciiOffset { get; set; } = -1;

    [JsonPropertyName("modelAsciiLen")]
    public int ModelAsciiLen { get; set; } = 0;

    [JsonPropertyName("rfAddrOffset")]
    public int RfAddrOffset { get; set; } = -1;

    [JsonPropertyName("wiredAutoCharge")]
    public bool WiredAutoCharge { get; set; } = true;

    [JsonPropertyName("bluetoothKeywords")]
    public List<string> BluetoothKeywords { get; set; } = new();

    [JsonPropertyName("audioKeywords")]
    public List<string> AudioKeywords { get; set; } = new();

    [JsonPropertyName("endurance")]
    public EnduranceConfig? Endurance { get; set; }

    [JsonPropertyName("notes")]
    public string Notes { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = "AI Agent";
}

public sealed class EnduranceConfig
{
    [JsonPropertyName("batteryMah")]
    public int BatteryMah { get; set; } = 2000;

    [JsonPropertyName("hoursRgbOn")]
    public double HoursRgbOn { get; set; } = 40;

    [JsonPropertyName("hoursRgbOff")]
    public double HoursRgbOff { get; set; } = 100;

    [JsonPropertyName("chargeHours")]
    public double ChargeHours { get; set; } = 4.0;
}

public sealed class ManagedDeviceState
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Category { get; set; } = "other"; // mouse | keyboard | headset | gamepad | other
    public string Protocol { get; set; } = string.Empty;
    public string VidPid { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string Author { get; set; } = string.Empty;
    public string Notes { get; set; } = string.Empty;

    public bool Connected { get; set; }
    public bool WiredConnected { get; set; }
    public bool DongleConnected { get; set; }
    public bool BluetoothConnected { get; set; }
    public string Transport { get; set; } = "offline"; // dual | wired | 2.4g | bluetooth | offline

    // Power / Battery
    public int? BatteryPercent { get; set; } // Real hardware or Bluetooth %
    public string BatterySource { get; set; } = "none"; // hid-hardware | bluetooth-os | estimated | none
    public string ChargingState { get; set; } = "unknown"; // discharging | charging | full | unknown
    public bool IsCharging { get; set; }
    public bool ManualCharging { get; set; }
    public double ChargingMinutes { get; set; }

    // Endurance estimation (used only when hardware doesn't report exact % over 2.4G)
    public bool HasEnduranceModel { get; set; }
    public int BatteryMah { get; set; }
    public double EstimatedPercent { get; set; } = 100.0;
    public double EstimatedRemainingHours { get; set; }
    public bool RgbEnabled { get; set; }
    public double HoursRgbOn { get; set; }
    public double HoursRgbOff { get; set; }

    // Hardware telemetry
    public string ModelId { get; set; } = "--";
    public string RfAddress { get; set; } = "--:--:--:--";
    public string RawHex { get; set; } = string.Empty;
    public int BatteryByteIndex { get; set; } = -1;
    public int ChargingByteIndex { get; set; } = -1;
    public string PollStatus { get; set; } = string.Empty;

    // Headset CoreAudio live fields
    public bool HasAudio { get; set; }
    public int VolumePercent { get; set; }
    public bool IsMuted { get; set; }
    public double AudioPeak { get; set; }
    public bool IsDefaultAudio { get; set; }
    public string AudioEndpointName { get; set; } = string.Empty;
    public List<string> AudioKeywords { get; set; } = new();

    // Keyboard live fields
    public bool CapsLock { get; set; }
    public bool NumLock { get; set; }
    public bool ScrollLock { get; set; }
    public int IdleSeconds { get; set; }
}

public sealed class SystemSnapshot
{
    public string Timestamp { get; set; } = string.Empty;
    public string Version { get; set; } = "1.0.0";
    public int TotalCount { get; set; }
    public int OnlineCount { get; set; }
    public List<ManagedDeviceState> Devices { get; set; } = new();
    public AppSettings Settings { get; set; } = new();
    public List<DiscoveredHidInterface> VendorHidDevices { get; set; } = new();
    public int TotalHidCount { get; set; }
    public bool LocalApiRunning { get; set; }
    public string LocalApiUrl { get; set; } = string.Empty;
    public string DriversDirectory { get; set; } = string.Empty;
    public string ExePath { get; set; } = string.Empty;
    public bool AntigravityConnected { get; set; }
    public bool CodexConnected { get; set; }
    public List<string> Diagnostics { get; set; } = new();
}

public sealed class AppSettings
{
    public string Theme { get; set; } = "minimal"; // minimal | minimal-dark | liquid-glass
    public bool StartupAnimation { get; set; } = true;
    public int PollIntervalMs { get; set; } = 1000;
    public bool LowBatteryAlertEnabled { get; set; } = true;
    public int LowBatteryAlertPercent { get; set; } = 20;
    public bool CloseToTray { get; set; } = true;
    public bool AutoStart { get; set; }
    public bool MiniHudVisible { get; set; }
    public bool AlwaysOnTop { get; set; }
    public double MiniHudLeft { get; set; } = -1;
    public double MiniHudTop { get; set; } = -1;
    public double WindowWidth { get; set; } = 1160;
    public double WindowHeight { get; set; } = 720;
}

public sealed class DeviceRuntimeMemory
{
    public double EstimatedPercent { get; set; } = 100.0;
    public bool RgbEnabled { get; set; }
    public bool ManualCharging { get; set; }
}

public sealed class PersistedState
{
    public AppSettings Settings { get; set; } = new();
    public Dictionary<string, DeviceRuntimeMemory> DeviceMemories { get; set; } = new();
    public DateTime LastUpdatedUtc { get; set; } = DateTime.UtcNow;
}

public sealed class HidProbeResult
{
    public bool Success { get; set; }
    public string Message { get; set; } = string.Empty;
    public string InterfacePath { get; set; } = string.Empty;
    public string SentHex { get; set; } = string.Empty;
    public string ReceivedHex { get; set; } = string.Empty;
    public int ReceivedLength { get; set; }
    public string AsciiPreview { get; set; } = string.Empty;
    public Dictionary<string, string> CandidateBytes { get; set; } = new();
}

public sealed class UiActionMessage
{
    [JsonPropertyName("action")]
    public string Action { get; set; } = string.Empty;

    [JsonPropertyName("device")]
    public string? Device { get; set; }

    [JsonPropertyName("value")]
    public double? Value { get; set; }

    [JsonPropertyName("flag")]
    public bool? Flag { get; set; }

    [JsonPropertyName("text")]
    public string? Text { get; set; }
}
