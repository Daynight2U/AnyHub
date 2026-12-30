using AnyHub.Services;

namespace AnyHub;

public static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Any(a => a.Equals("--mcp", StringComparison.OrdinalIgnoreCase)))
        {
            return McpServer.RunStdio();
        }

        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
