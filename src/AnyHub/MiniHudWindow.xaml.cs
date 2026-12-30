using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Web.WebView2.Core;
using AnyHub.Models;
using AnyHub.Services;

namespace AnyHub;

public partial class MiniHudWindow : Window
{
    private const int WM_NCLBUTTONDOWN = 0x00A1;
    private const int HT_CAPTION = 0x02;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    private readonly HardwareMonitor _monitor;
    private readonly Action _showMain;
    private bool _webReady;

    [DllImport("user32.dll")]
    private static extern bool ReleaseCapture();

    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    public MiniHudWindow(HardwareMonitor monitor, Action showMain)
    {
        InitializeComponent();
        _monitor = monitor;
        _showMain = showMain;

        var s = _monitor.State.Settings;
        if (s.MiniHudLeft >= 0 && s.MiniHudTop >= 0)
        {
            Left = s.MiniHudLeft;
            Top = s.MiniHudTop;
        }
        else
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - Width - 20;
            Top = area.Top + 18;
        }

        SourceInitialized += (_, _) =>
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        };
        Loaded += OnLoaded;
        LocationChanged += (_, _) => _monitor.UpdateMiniPosition(Left, Top);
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
            WebView.CoreWebView2.Settings.IsStatusBarEnabled = false;
            WebView.CoreWebView2.Settings.IsZoomControlEnabled = false;
            WebView.CoreWebView2.WebMessageReceived += OnWebMessageReceived;

            string uiPath = Path.Combine(AppContext.BaseDirectory, "ui", "mini.html");
            WebView.CoreWebView2.Navigate(new Uri(uiPath).AbsoluteUri);
        }
        catch { }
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
                case "dragMini":
                    var helper = new WindowInteropHelper(this);
                    ReleaseCapture();
                    SendMessage(helper.Handle, WM_NCLBUTTONDOWN, HT_CAPTION, 0);
                    break;
                case "showMain":
                    _showMain();
                    break;
            }
        }
        catch { }
    }
}
