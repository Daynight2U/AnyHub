using System.Windows;

namespace AnyHub.Installer;

public partial class App : System.Windows.Application
{
    private void OnStartup(object sender, StartupEventArgs e)
    {
        bool isUninstall = e.Args.Any(a => a.Equals("--uninstall", StringComparison.OrdinalIgnoreCase));
        string? customDir = null;
        for (int i = 0; i < e.Args.Length - 1; i++)
        {
            if (e.Args[i].Equals("--dir", StringComparison.OrdinalIgnoreCase))
                customDir = e.Args[i + 1];
        }

        var win = new MainWindow(isUninstall, customDir);
        win.Show();
    }
}
