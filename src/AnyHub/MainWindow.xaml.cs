using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using AnyHub.Models;
using AnyHub.Services;

namespace AnyHub;

public partial class MainWindow : Window
{
    private const int WM_DEVICECHANGE = 0x0219;
    private const int DBT_DEVICEARRIVAL = 0x8000;
    private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    private const int DBT_DEVNODES_CHANGED = 0x0007;
    private const int DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HT_CAPTION = 0x02;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private static readonly Guid GUID_DEVINTERFACE_HID = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    [StructLayout(LayoutKind.Sequential)]
    private struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public short dbcc_name;
    }

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterDeviceNotification(IntPtr recipient, IntPtr notificationFilter, int flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterDeviceNotification(IntPtr handle);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly HardwareMonitor _monitor;
    private readonly RawInputService _rawInput = new();
    private readonly AudioService _fastAudio = new();
    private CancellationTokenSource? _audioStreamCts;
    private readonly Action _toggleMiniHud;
    private readonly Action _hideToTray;
    private readonly Action _exitApp;
    private bool _webReady;
    private HwndSource? _hwndSource;
    private IntPtr _devNotifyHandle = IntPtr.Zero;

    public MainWindow(HardwareMonitor monitor, Action toggleMiniHud, Action hideToTray, Action exitApp)
    {
        InitializeComponent();
        _monitor = monitor;
        _toggleMiniHud = toggleMiniHud;
        _hideToTray = hideToTray;
        _exitApp = exitApp;

        _rawInput.KeyEvent += (code, down) => PostRawJson(new { rawType = "key", code, down });
        _rawInput.MouseButtonEvent += (btn, down) => PostRawJson(new { rawType = "mouseBtn", btn, down });
        _rawInput.MousePollingRateUpdated += (hz, peak) => PostRawJson(new { rawType = "mouseHz", hz, peak });

        Topmost = _monitor.State.Settings.AlwaysOnTop;
        if (_monitor.State.Settings.WindowWidth >= MinWidth && _monitor.State.Settings.WindowHeight >= MinHeight)
        {
            Width = _monitor.State.Settings.WindowWidth;
            Height = _monitor.State.Settings.WindowHeight;
        }

        ApplyWindowBackdropColor(_monitor.State.Settings.Theme);
        try
        {
            string icoPath = Path.Combine(AppContext.BaseDirectory, "assets", "app.ico");
            if (File.Exists(icoPath))
                Icon = BitmapFrame.Create(new Uri(icoPath));
        }
        catch { }

        StateChanged += OnWindowStateChanged;
        SizeChanged += OnWindowSizeChanged;
        SourceInitialized += OnSourceInitialized;
        Loaded += OnLoaded;
        Closing += OnClosing;
        Closed += OnClosed;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var helper = new WindowInteropHelper(this);
        IntPtr hwnd = helper.Handle;

        // Native Windows 11 rounded corners + shadow (zero WebView2 airspace bugs)
        int pref = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));

        _hwndSource = HwndSource.FromHwnd(hwnd);
        _hwndSource?.AddHook(WndProc);
        _rawInput.Register(hwnd);

        var dbi = new DEV_BROADCAST_DEVICEINTERFACE
        {
            dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
            dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
            dbcc_classguid = GUID_DEVINTERFACE_HID
        };
        IntPtr ptr = Marshal.AllocHGlobal(dbi.dbcc_size);
        try
        {
            Marshal.StructureToPtr(dbi, ptr, false);
            _devNotifyHandle = RegisterDeviceNotification(hwnd, ptr, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(ptr);
        }
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            string userDataDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "AnyHub",
                "WebView2");
            var env = await CoreWebView2Environment.CreateAsync(null, userDataDir);
            await WebView.EnsureCoreWebView2Async(env);

            WebView.CoreWebView2.Settings.AreDefaultContextMenusEnabled = false;
            WebView.CoreWebView2.Settings.AreBrowserAcceleratorKeysEnabled = false;
            WebView.CoreWebView2.Settings.IsSwipeNavigationEnabled = false;
            WebView.CoreWebView2.Settings.AreDevToolsEnabled = true;
            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

            string uiPath = Path.Combine(AppContext.BaseDirectory, "ui", "index.html");
            string bootFlag = _monitor.State.Settings.StartupAnimation ? "1" : "0";
            string theme = Uri.EscapeDataString(_monitor.State.Settings.Theme ?? "minimal");
            string uri = $"{new Uri(uiPath).AbsoluteUri}?boot={bootFlag}&theme={theme}";
            WebView.CoreWebView2.Navigate(uri);
        }
        catch (Exception ex)
        {
            System.Windows.MessageBox.Show($"WebView2 初始化失败: {ex.Message}\n\n请确认系统已安装 Microsoft Edge WebView2 Runtime。", "AnyHub");
        }
    }

    private void ApplyWindowBackdropColor(string? theme)
    {
        var hex = theme switch
        {
            "minimal" => "#ECEEF1",
            "minimal-dark" => "#0D0E11",
            "liquid-glass" => "#10141D",
            _ => "#ECEEF1"
        };
        try
        {
            var mediaColor = (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(hex);
            Background = new System.Windows.Media.SolidColorBrush(mediaColor);
            WebView.DefaultBackgroundColor = System.Drawing.ColorTranslator.FromHtml(hex);
        }
        catch { }
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        bool isMax = WindowState == WindowState.Maximized;
        RootGrid.Margin = isMax ? new Thickness(7) : new Thickness(0);
        PostRawJson(new { rawType = "winState", maximized = isMax });
    }

    private void OnWindowSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (WindowState == WindowState.Normal && IsLoaded)
        {
            _monitor.UpdateWindowSize(ActualWidth, ActualHeight);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (System.Windows.Application.Current is App app && !app.IsExiting)
        {
            if (_monitor.State.Settings.CloseToTray)
            {
                e.Cancel = true;
                _hideToTray();
            }
            else
            {
                _exitApp();
            }
        }
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        StopAudioMeterStream();
        _rawInput.Unregister();
        if (_devNotifyHandle != IntPtr.Zero)
        {
            UnregisterDeviceNotification(_devNotifyHandle);
            _devNotifyHandle = IntPtr.Zero;
        }
        _hwndSource?.RemoveHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == RawInputService.WM_INPUT)
        {
            _rawInput.ProcessWmInput(lParam);
        }
        else if (msg == WM_DEVICECHANGE)
        {
            int evt = wParam.ToInt32();
            if (evt == DBT_DEVICEARRIVAL || evt == DBT_DEVICEREMOVECOMPLETE || evt == DBT_DEVNODES_CHANGED)
            {
                _monitor.TriggerHotPlugRescan();
            }
        }
        return IntPtr.Zero;
    }

    private void StartAudioMeterStream(string? deviceId)
    {
        StopAudioMeterStream();
        var keywords = _monitor.GetAudioKeywordsForDevice(deviceId);
        var cts = new CancellationTokenSource();
        _audioStreamCts = cts;
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                try
                {
                    var (peak, left, right) = _fastAudio.GetFastStereoPeak(keywords);
                    PostRawJson(new { rawType = "audioPeak", peak, left, right });
                    await Task.Delay(33, cts.Token); // ~30Hz real-time CoreAudio stereo peak
                }
                catch (OperationCanceledException) { break; }
                catch { await Task.Delay(150, cts.Token); }
            }
        });
    }

    private void StopAudioMeterStream()
    {
        if (_audioStreamCts != null)
        {
            _audioStreamCts.Cancel();
            _audioStreamCts.Dispose();
            _audioStreamCts = null;
        }
    }

    private void PostRawJson(object payload)
    {
        string json = JsonSerializer.Serialize(payload);
        Dispatcher.BeginInvoke(() =>
        {
            if (!_webReady || WebView.CoreWebView2 == null) return;
            try { WebView.CoreWebView2.PostWebMessageAsJson(json); }
            catch { }
        });
    }

    public void PushSnapshot(SystemSnapshot snapshot)
    {
        string json = JsonSerializer.Serialize(snapshot);
        Dispatcher.BeginInvoke(() =>
        {
            if (!_webReady || WebView.CoreWebView2 == null) return;
            try { WebView.CoreWebView2.PostWebMessageAsJson(json); }
            catch { }
        });
    }

    private void OnWebMessageReceived(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        try
        {
            var msg = JsonSerializer.Deserialize<UiActionMessage>(e.WebMessageAsJson);
            if (msg == null) return;

            switch (msg.Action)
            {
                case "ready":
                    _webReady = true;
                    PushSnapshot(_monitor.LatestSnapshot);
                    break;

                case "dragWindow":
                    var helper = new WindowInteropHelper(this);
                    ReleaseCapture();
                    SendMessage(helper.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                    break;

                case "minimizeWindow":
                    WindowState = WindowState.Minimized;
                    break;

                case "toggleMaximize":
                    WindowState = WindowState == WindowState.Maximized
                        ? WindowState.Normal
                        : WindowState.Maximized;
                    break;

                case "closeWindow":
                    if (_monitor.State.Settings.CloseToTray)
                        _hideToTray();
                    else
                        _exitApp();
                    break;

                case "toggleMiniHud":
                    _toggleMiniHud();
                    break;

                case "togglePin":
                    Topmost = msg.Flag ?? !Topmost;
                    _monitor.UpdateSettings(alwaysOnTop: Topmost);
                    break;

                case "setAutoStart":
                    _monitor.SetAutoStart(msg.Flag ?? false);
                    break;

                case "setTheme":
                    if (!string.IsNullOrWhiteSpace(msg.Text))
                    {
                        _monitor.SetTheme(msg.Text);
                        ApplyWindowBackdropColor(msg.Text);
                    }
                    break;

                case "setStartupAnimation":
                    _monitor.UpdateSettings(startupAnimation: msg.Flag ?? true);
                    break;

                case "setPollInterval":
                    if (msg.Value.HasValue)
                        _monitor.UpdateSettings(pollIntervalMs: (int)msg.Value.Value);
                    break;

                case "setLowBatteryAlert":
                    _monitor.UpdateSettings(lowBatteryAlertEnabled: msg.Flag ?? true);
                    break;

                case "setLowBatteryThreshold":
                    if (msg.Value.HasValue)
                        _monitor.UpdateSettings(lowBatteryAlertPercent: (int)msg.Value.Value);
                    break;

                case "setCloseToTray":
                    _monitor.UpdateSettings(closeToTray: msg.Flag ?? true);
                    break;

                case "rescan":
                    _monitor.ForceRefresh();
                    break;

                case "setDeviceVolume":
                    if (!string.IsNullOrWhiteSpace(msg.Device) && msg.Value.HasValue)
                        _monitor.SetDeviceVolume(msg.Device, (int)Math.Round(msg.Value.Value));
                    break;

                case "toggleDeviceMute":
                    if (!string.IsNullOrWhiteSpace(msg.Device))
                        _monitor.ToggleDeviceMute(msg.Device);
                    break;

                case "calibrateBattery":
                    if (!string.IsNullOrWhiteSpace(msg.Device) && msg.Value.HasValue)
                        _monitor.CalibrateBattery(msg.Device, msg.Value.Value);
                    break;

                case "setRgbMode":
                    if (!string.IsNullOrWhiteSpace(msg.Device) && msg.Flag.HasValue)
                        _monitor.SetRgbMode(msg.Device, msg.Flag.Value);
                    break;

                case "setManualCharging":
                    if (!string.IsNullOrWhiteSpace(msg.Device) && msg.Flag.HasValue)
                        _monitor.SetManualCharging(msg.Device, msg.Flag.Value);
                    break;

                case "setTestMode":
                    string mode = msg.Text ?? "none";
                    _rawInput.SetActiveMode(mode is "mouse" or "keyboard" ? mode : "none");
                    if (mode == "headset") StartAudioMeterStream(msg.Device);
                    else StopAudioMeterStream();
                    break;

                case "resetMousePeak":
                    _rawInput.ResetMousePeak();
                    break;

                case "copyAiReport":
                    string report = _monitor.BuildAiReverseEngineeringReport();
                    System.Windows.Clipboard.SetText(report);
                    _monitor.ForceRefresh();
                    break;

                case "copyAgentConfig":
                    string snippet = (msg.Text ?? "") switch
                    {
                        "claude" => AgentConfigGenerator.BuildClaudeCodeCommand(),
                        "codex" => AgentConfigGenerator.BuildCodexTomlSnippet(),
                        "workbuddy" => AgentConfigGenerator.BuildStandardMcpJson(),
                        "deepseek" => AgentConfigGenerator.BuildDeepSeekHarnessSnippet(),
                        "firstPrompt" => AgentConfigGenerator.BuildFirstRunPrompt(),
                        _ => AgentConfigGenerator.BuildStandardMcpJson()
                    };
                    System.Windows.Clipboard.SetText(snippet);
                    break;

                case "installAntigravityConfig":
                    var (_, agyMsg) = AgentConfigGenerator.AutoInstallAntigravityConfig();
                    PostRawJson(new { rawType = "toast", message = agyMsg });
                    _monitor.ForceRefresh();
                    break;

                case "uninstallAntigravityConfig":
                    var (_, agyRmMsg) = AgentConfigGenerator.UninstallAntigravityConfig();
                    PostRawJson(new { rawType = "toast", message = agyRmMsg });
                    _monitor.ForceRefresh();
                    break;

                case "installCodexConfig":
                    var (_, codexMsg) = AgentConfigGenerator.AutoInstallCodexConfig();
                    PostRawJson(new { rawType = "toast", message = codexMsg });
                    _monitor.ForceRefresh();
                    break;

                case "openDriversFolder":
                    try
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                        {
                            FileName = _monitor.Engine.DriversDirectory,
                            UseShellExecute = true
                        });
                    }
                    catch { }
                    break;

                case "removeDriver":
                    if (!string.IsNullOrWhiteSpace(msg.Device))
                    {
                        _monitor.Engine.RemoveProfile(msg.Device);
                        _monitor.ForceRefresh();
                    }
                    break;
            }
        }
        catch { }
    }
}
