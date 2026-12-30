using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace AnyHub.Installer;

public partial class MainWindow : Window
{
    private const string AppName = "AnyHub";
    private const string AppVersion = "1.0.0";
    private const string UninstallRegPath = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\AnyHub";
    private const string RunRegPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWCP_ROUND = 2;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private readonly bool _isUninstall;
    private bool _finished;

    public MainWindow(bool isUninstall, string? customDir)
    {
        InitializeComponent();
        _isUninstall = isUninstall;

        SourceInitialized += (_, _) =>
        {
            int pref = DWMWCP_ROUND;
            DwmSetWindowAttribute(new WindowInteropHelper(this).Handle, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, sizeof(int));
        };

        string defaultDir = customDir ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Programs",
            "AnyHub");
        PathBox.Text = defaultDir;

        if (_isUninstall)
        {
            Title = "卸载 AnyHub";
            TitleText.Text = "UNINSTALL ANYHUB";
            SubtitleText.Text = "将移除 AnyHub 程序文件与快捷方式（保留个人 drivers/*.json 数据）";
            PathBox.IsReadOnly = true;
            BrowseBtn.IsEnabled = false;
            ChkDesktop.Visibility = Visibility.Collapsed;
            ChkAutoStart.Visibility = Visibility.Collapsed;
            ChkLaunch.Content = "同时清理个人配置与外置驱动 (%LOCALAPPDATA%\\AnyHub)";
            ChkLaunch.IsChecked = false;
            StatusText.Text = "点击下方「确认卸载」即可安全移除 AnyHub。";
            PrimaryBtn.Content = "确认卸载";
        }
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    private void OnBrowseClick(object sender, RoutedEventArgs e)
    {
        using var dlg = new Forms.FolderBrowserDialog
        {
            Description = "选择 AnyHub 安装目录",
            SelectedPath = PathBox.Text
        };
        if (dlg.ShowDialog() == Forms.DialogResult.OK && !string.IsNullOrWhiteSpace(dlg.SelectedPath))
        {
            string chosen = dlg.SelectedPath;
            if (!chosen.EndsWith("AnyHub", StringComparison.OrdinalIgnoreCase))
                chosen = Path.Combine(chosen, "AnyHub");
            PathBox.Text = chosen;
        }
    }

    private async void OnPrimaryClick(object sender, RoutedEventArgs e)
    {
        if (_finished)
        {
            Close();
            return;
        }

        PrimaryBtn.IsEnabled = false;
        CancelBtn.IsEnabled = false;
        BrowseBtn.IsEnabled = false;
        ProgressBar.Visibility = Visibility.Visible;

        if (_isUninstall)
            await RunUninstallAsync();
        else
            await RunInstallAsync();
    }

    private async Task RunInstallAsync()
    {
        string targetDir = PathBox.Text.Trim();
        bool makeDesktop = ChkDesktop.IsChecked == true;
        bool autoStart = ChkAutoStart.IsChecked == true;
        bool launchAfter = ChkLaunch.IsChecked == true;

        try
        {
            StatusText.Text = "正在检查并关闭运行中的 AnyHub 进程...";
            ProgressBar.Value = 12;
            await Task.Run(StopRunningAnyHub);

            StatusText.Text = "正在解压 AnyHub 程序文件...";
            ProgressBar.Value = 30;
            Directory.CreateDirectory(targetDir);

            await Task.Run(() =>
            {
                using Stream? zipStream = Assembly.GetExecutingAssembly().GetManifestResourceStream("AnyHub.payload.zip");
                if (zipStream == null)
                    throw new InvalidOperationException("安装包未内嵌 AnyHub 程序负载 (payload.zip)。请通过 scripts/build-release.ps1 构建。");

                using var archive = new ZipArchive(zipStream, ZipArchiveMode.Read);
                int total = Math.Max(1, archive.Entries.Count);
                int done = 0;

                foreach (var entry in archive.Entries)
                {
                    string destPath = Path.GetFullPath(Path.Combine(targetDir, entry.FullName));
                    if (!destPath.StartsWith(Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (string.IsNullOrEmpty(entry.Name))
                    {
                        Directory.CreateDirectory(destPath);
                    }
                    else
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
                        entry.ExtractToFile(destPath, overwrite: true);
                    }

                    done++;
                    double pct = 30 + (done / (double)total) * 52;
                    Dispatcher.BeginInvoke(() => ProgressBar.Value = pct);
                }
            });

            StatusText.Text = "正在创建快捷方式与卸载注册项...";
            ProgressBar.Value = 86;

            string exePath = Path.Combine(targetDir, "AnyHub.exe");
            string iconPath = Path.Combine(targetDir, "assets", "app.ico");
            string uninstallerPath = Path.Combine(targetDir, "Uninstall.exe");

            await Task.Run(() =>
            {
                string selfExe = Environment.ProcessPath ?? string.Empty;
                if (!string.IsNullOrEmpty(selfExe) && File.Exists(selfExe) && !string.Equals(selfExe, uninstallerPath, StringComparison.OrdinalIgnoreCase))
                {
                    File.Copy(selfExe, uninstallerPath, overwrite: true);
                }

                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
                Directory.CreateDirectory(startMenuDir);
                CreateShortcut(Path.Combine(startMenuDir, "AnyHub.lnk"), exePath, targetDir, iconPath, "AnyHub AI-Native Peripheral Hub");
                CreateShortcut(Path.Combine(startMenuDir, "卸载 AnyHub.lnk"), uninstallerPath, targetDir, iconPath, "Uninstall AnyHub", $"--uninstall --dir \"{targetDir}\"");

                if (makeDesktop)
                {
                    string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AnyHub.lnk");
                    CreateShortcut(desktopLnk, exePath, targetDir, iconPath, "AnyHub AI-Native Peripheral Hub");
                }

                using (var runKey = Registry.CurrentUser.CreateSubKey(RunRegPath))
                {
                    if (autoStart) runKey?.SetValue(AppName, $"\"{exePath}\" --minimized");
                    else runKey?.DeleteValue(AppName, throwOnMissingValue: false);
                }

                using var reg = Registry.CurrentUser.CreateSubKey(UninstallRegPath);
                reg?.SetValue("DisplayName", AppName);
                reg?.SetValue("DisplayVersion", AppVersion);
                reg?.SetValue("Publisher", "AnyHub Open Source");
                reg?.SetValue("DisplayIcon", File.Exists(iconPath) ? iconPath : exePath);
                reg?.SetValue("InstallLocation", targetDir);
                reg?.SetValue("UninstallString", $"\"{uninstallerPath}\" --uninstall --dir \"{targetDir}\"");
                reg?.SetValue("NoModify", 1, RegistryValueKind.DWord);
                reg?.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            });

            ProgressBar.Value = 100;
            StatusText.Text = $"✓ 安装完成！已部署至 {targetDir}";
            _finished = true;
            PrimaryBtn.Content = "完成";
            PrimaryBtn.IsEnabled = true;

            if (launchAfter && File.Exists(exePath))
            {
                Process.Start(new ProcessStartInfo { FileName = exePath, WorkingDirectory = targetDir, UseShellExecute = true });
                Close();
            }
        }
        catch (Exception ex)
        {
            StatusText.Text = $"安装失败: {ex.Message}";
            PrimaryBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
            BrowseBtn.IsEnabled = true;
        }
    }

    private async Task RunUninstallAsync()
    {
        string targetDir = PathBox.Text.Trim();
        bool purgeData = ChkLaunch.IsChecked == true;

        try
        {
            StatusText.Text = "正在停止 AnyHub 并移除快捷方式...";
            ProgressBar.Value = 25;

            await Task.Run(() =>
            {
                StopRunningAnyHub();

                string desktopLnk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "AnyHub.lnk");
                if (File.Exists(desktopLnk)) File.Delete(desktopLnk);

                string startMenuDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), AppName);
                if (Directory.Exists(startMenuDir)) Directory.Delete(startMenuDir, recursive: true);

                using (var runKey = Registry.CurrentUser.OpenSubKey(RunRegPath, writable: true))
                    runKey?.DeleteValue(AppName, throwOnMissingValue: false);

                Registry.CurrentUser.DeleteSubKeyTree(UninstallRegPath, throwOnMissingSubKey: false);

                if (purgeData)
                {
                    string appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AnyHub");
                    if (Directory.Exists(appData)) Directory.Delete(appData, recursive: true);
                }

                // Schedule self-delete of install directory after uninstaller exits
                if (Directory.Exists(targetDir))
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = "cmd.exe",
                        Arguments = $"/c ping 127.0.0.1 -n 3 > nul & rd /s /q \"{targetDir}\"",
                        CreateNoWindow = true,
                        UseShellExecute = false
                    });
                }
            });

            ProgressBar.Value = 100;
            StatusText.Text = "✓ AnyHub 已成功卸载。";
            _finished = true;
            PrimaryBtn.Content = "关闭";
            PrimaryBtn.IsEnabled = true;
        }
        catch (Exception ex)
        {
            StatusText.Text = $"卸载异常: {ex.Message}";
            PrimaryBtn.IsEnabled = true;
            CancelBtn.IsEnabled = true;
        }
    }

    private static void StopRunningAnyHub()
    {
        foreach (var p in Process.GetProcessesByName("AnyHub"))
        {
            try
            {
                p.Kill(entireProcessTree: true);
                p.WaitForExit(3000);
            }
            catch { }
        }
    }

    private static void CreateShortcut(string shortcutPath, string targetPath, string workingDir, string iconPath, string description, string arguments = "")
    {
        Type? shellType = Type.GetTypeFromProgID("WScript.Shell");
        if (shellType == null) return;
        dynamic? shell = Activator.CreateInstance(shellType);
        if (shell == null) return;
        dynamic shortcut = shell.CreateShortcut(shortcutPath);
        shortcut.TargetPath = targetPath;
        shortcut.WorkingDirectory = workingDir;
        shortcut.Arguments = arguments;
        shortcut.Description = description;
        if (File.Exists(iconPath)) shortcut.IconLocation = iconPath;
        shortcut.Save();
    }
}
