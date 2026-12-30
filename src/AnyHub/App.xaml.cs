using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows;
using AnyHub.Models;
using AnyHub.Services;
using Forms = System.Windows.Forms;

namespace AnyHub;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private StateStore? _store;
    private DriverEngine? _engine;
    private HardwareMonitor? _monitor;
    private LocalApiServer? _localApi;
    private MainWindow? _mainWindow;
    private MiniHudWindow? _miniWindow;
    private Forms.NotifyIcon? _trayIcon;

    public bool IsExiting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "AnyHub_SingleInstance_Mutex", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        _store = new StateStore();
        _engine = new DriverEngine(enableWatcher: true);
        _monitor = new HardwareMonitor(_store, _engine);
        _localApi = new LocalApiServer(_monitor, _engine);
        _localApi.Start();
        _monitor.LocalApiRunningProvider = () => _localApi?.IsRunning ?? false;

        _mainWindow = new MainWindow(_monitor, ToggleMiniHud, HideMainToTray, ExitApp);
        _miniWindow = new MiniHudWindow(_monitor, ShowMainWindow);

        SetupTrayIcon();

        _monitor.SnapshotUpdated += OnSnapshotUpdated;
        _monitor.AlertRaised += OnAlertRaised;
        _monitor.Start();

        bool startMinimized = e.Args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
        if (!startMinimized)
        {
            ShowMainWindow();
        }

        if (_monitor.State.Settings.MiniHudVisible)
        {
            _miniWindow.Show();
        }
    }

    private void SetupTrayIcon()
    {
        _trayIcon = new Forms.NotifyIcon
        {
            Icon = CreateTrayIcon(),
            Visible = true,
            Text = "AnyHub · 通用无线外设控制中枢"
        };

        var menu = new Forms.ContextMenuStrip();
        menu.Items.Add("展开 AnyHub 主面板", null, (_, _) => Dispatcher.Invoke(ShowMainWindow));
        menu.Items.Add("开关桌面迷你悬浮条", null, (_, _) => Dispatcher.Invoke(ToggleMiniHud));
        menu.Items.Add(new Forms.ToolStripSeparator());

        var themeMenu = new Forms.ToolStripMenuItem("切换外观风格");
        themeMenu.DropDownItems.Add("极简白 (Minimal Light)", null, (_, _) => _monitor?.SetTheme("minimal"));
        themeMenu.DropDownItems.Add("极简黑 (Minimal Dark)", null, (_, _) => _monitor?.SetTheme("minimal-dark"));
        themeMenu.DropDownItems.Add("液态玻璃 (Liquid Glass)", null, (_, _) => _monitor?.SetTheme("liquid-glass"));
        menu.Items.Add(themeMenu);

        menu.Items.Add("打开外置驱动目录", null, (_, _) =>
        {
            if (_engine == null) return;
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = _engine.DriversDirectory,
                    UseShellExecute = true
                });
            }
            catch { }
        });

        menu.Items.Add("复制全机 HID 逆向报告", null, (_, _) =>
        {
            if (_monitor == null) return;
            string report = _monitor.BuildAiReverseEngineeringReport();
            Dispatcher.Invoke(() => System.Windows.Clipboard.SetText(report));
            _trayIcon?.ShowBalloonTip(2200, "AnyHub", "已复制全机 HID 采集报告，可直接粘贴给 AI 助手生成驱动 JSON！", Forms.ToolTipIcon.Info);
        });

        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("立即重扫硬件", null, (_, _) => _monitor?.ForceRefresh());
        menu.Items.Add("退出 AnyHub", null, (_, _) => Dispatcher.Invoke(ExitApp));

        _trayIcon.ContextMenuStrip = menu;
        _trayIcon.MouseClick += (_, args) =>
        {
            if (args.Button == Forms.MouseButtons.Left)
            {
                Dispatcher.Invoke(() =>
                {
                    if (_mainWindow != null && _mainWindow.IsVisible && _mainWindow.WindowState != WindowState.Minimized)
                        HideMainToTray();
                    else
                        ShowMainWindow();
                });
            }
        };
    }

    private void OnSnapshotUpdated(SystemSnapshot snap)
    {
        _mainWindow?.PushSnapshot(snap);
        _miniWindow?.PushSnapshot(snap);

        if (_trayIcon != null)
        {
            string tip;
            if (snap.Devices.Count == 0)
            {
                tip = "AnyHub · 等待 AI Agent 接入外设";
            }
            else
            {
                var parts = snap.Devices.Take(3).Select(d =>
                {
                    string shortName = d.Name.Length > 10 ? d.Name[..10] : d.Name;
                    if (!d.Connected) return $"{shortName} 离线";
                    if (d.BatteryPercent.HasValue)
                        return $"{shortName} {d.BatteryPercent.Value}%{(d.IsCharging ? "⚡" : "")}";
                    if (d.IsCharging)
                        return $"{shortName} 充电⚡";
                    if (d.HasEnduranceModel)
                        return $"{shortName} ~{Math.Round(d.EstimatedPercent)}%";
                    return $"{shortName} 在线";
                });
                tip = string.Join(" | ", parts);
            }

            if (tip.Length > 63) tip = tip[..63];
            Dispatcher.BeginInvoke(() =>
            {
                if (_trayIcon != null) _trayIcon.Text = tip;
            });
        }
    }

    private void OnAlertRaised(string title, string message)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _trayIcon?.ShowBalloonTip(4000, title, message, Forms.ToolTipIcon.Warning);
        });
    }

    private void ShowMainWindow()
    {
        if (_mainWindow == null) return;
        _mainWindow.Show();
        _mainWindow.WindowState = WindowState.Normal;
        _mainWindow.Activate();
        if (_monitor != null) _mainWindow.PushSnapshot(_monitor.LatestSnapshot);
    }

    private void HideMainToTray()
    {
        _mainWindow?.Hide();
    }

    private void ToggleMiniHud()
    {
        if (_miniWindow == null || _monitor == null) return;
        bool next = !_miniWindow.IsVisible;
        if (next)
        {
            _miniWindow.Show();
            _miniWindow.PushSnapshot(_monitor.LatestSnapshot);
        }
        else
        {
            _miniWindow.Hide();
        }
        _monitor.UpdateSettings(miniHudVisible: next);
    }

    private void ExitApp()
    {
        IsExiting = true;
        if (_trayIcon != null)
        {
            _trayIcon.Visible = false;
            _trayIcon.Dispose();
            _trayIcon = null;
        }
        _localApi?.Dispose();
        _monitor?.Dispose();
        _engine?.Dispose();
        _miniWindow?.Close();
        _mainWindow?.Close();
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        Shutdown();
    }

    private static Icon CreateTrayIcon()
    {
        try
        {
            string icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "assets", "app.ico");
            if (System.IO.File.Exists(icoPath))
                return new Icon(icoPath, new System.Drawing.Size(32, 32));
        }
        catch { }

        using var bmp = new Bitmap(32, 32);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        using var pen = new Pen(Color.FromArgb(255, 14, 165, 233), 2.5f);
        g.DrawEllipse(pen, 4, 4, 24, 24);
        return Icon.FromHandle(bmp.GetHicon());
    }
}
