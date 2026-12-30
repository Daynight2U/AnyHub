using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnyHub.Models;

namespace AnyHub.Services;

public sealed class LocalApiServer : IDisposable
{
    public const int DefaultPort = 47832;
    public string BaseUrl => $"http://127.0.0.1:{DefaultPort}";
    public bool IsRunning { get; private set; }

    private readonly HardwareMonitor _monitor;
    private readonly DriverEngine _engine;
    private readonly HidBusInspector _inspector = new();
    private readonly JsonSerializerOptions _jsonOpts = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;

    public LocalApiServer(HardwareMonitor monitor, DriverEngine engine)
    {
        _monitor = monitor;
        _engine = engine;
    }

    public void Start()
    {
        if (IsRunning) return;
        try
        {
            _listener = new HttpListener();
            _listener.Prefixes.Add($"http://127.0.0.1:{DefaultPort}/");
            _listener.Start();
            _cts = new CancellationTokenSource();
            IsRunning = true;
            _ = Task.Run(() => ServeLoopAsync(_cts.Token));
        }
        catch { IsRunning = false; }
    }

    private async Task ServeLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && _listener != null && _listener.IsListening)
        {
            try
            {
                var ctx = await _listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(ctx), ct);
            }
            catch { break; }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx)
    {
        var req = ctx.Request;
        var res = ctx.Response;
        res.Headers.Add("Access-Control-Allow-Origin", "*");
        res.Headers.Add("Access-Control-Allow-Methods", "GET, POST, DELETE, OPTIONS");
        res.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

        if (req.HttpMethod == "OPTIONS") { res.StatusCode = 204; res.Close(); return; }

        string path = (req.Url?.AbsolutePath ?? "/").TrimEnd('/').ToLowerInvariant();
        if (string.IsNullOrEmpty(path)) path = "/";

        try
        {
            if (req.HttpMethod == "GET" && (path == "/" || path == "/api/health"))
            {
                await WriteJsonAsync(res, 200, new
                {
                    name = "AnyHub Local Agent API",
                    version = "1.0.0",
                    running = true,
                    driversDirectory = _engine.DriversDirectory,
                    endpoints = new[]
                    {
                        "GET /api/status", "GET /api/hid/scan",
                        "POST /api/hid/probe-feature", "POST /api/hid/probe-io",
                        "GET /api/drivers", "POST /api/drivers", "DELETE /api/drivers/{id}",
                        "GET /api/openai-tools"
                    }
                });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/status")
            {
                await WriteJsonAsync(res, 200, _monitor.LatestSnapshot);
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/hid/scan")
            {
                bool vendorOnly = string.Equals(req.QueryString["vendorOnly"], "true", StringComparison.OrdinalIgnoreCase);
                var all = _inspector.DiscoverAll();
                if (vendorOnly) all = all.Where(x => x.UsagePageHex.StartsWith("0xFF", StringComparison.OrdinalIgnoreCase)).ToList();
                await WriteJsonAsync(res, 200, new { count = all.Count, devices = all });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/drivers")
            {
                await WriteJsonAsync(res, 200, new { driversDirectory = _engine.DriversDirectory, drivers = _engine.GetProfiles() });
                return;
            }

            if (req.HttpMethod == "GET" && path == "/api/openai-tools")
            {
                var tools = McpServer.GetToolDefinitions().Select(t =>
                {
                    var node = JsonSerializer.SerializeToNode(t)!.AsObject();
                    return new
                    {
                        type = "function",
                        function = new
                        {
                            name = node["name"]?.GetValue<string>(),
                            description = node["description"]?.GetValue<string>(),
                            parameters = node["inputSchema"]
                        }
                    };
                }).ToArray();
                await WriteJsonAsync(res, 200, new { apiBase = BaseUrl, tools });
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/hid/probe-feature")
            {
                var obj = JsonNode.Parse(await ReadBodyAsync(req))?.AsObject() ?? new JsonObject();
                var result = _engine.ProbeFeature(
                    obj["vid"]?.GetValue<string>() ?? "", obj["pid"]?.GetValue<string>() ?? "",
                    obj["usagePage"]?.GetValue<string>() ?? "FF00", obj["usage"]?.GetValue<string>() ?? "0001",
                    obj["queryHex"]?.GetValue<string>() ?? "", obj["reportLength"]?.GetValue<int>() ?? 33,
                    obj["responseDelayMs"]?.GetValue<int>() ?? 30, obj["handshakeHex"]?.GetValue<string>());
                await WriteJsonAsync(res, result.Success ? 200 : 400, result);
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/hid/probe-io")
            {
                var obj = JsonNode.Parse(await ReadBodyAsync(req))?.AsObject() ?? new JsonObject();
                var result = _engine.ProbeIo(
                    obj["vid"]?.GetValue<string>() ?? "", obj["pid"]?.GetValue<string>() ?? "",
                    obj["usagePage"]?.GetValue<string>() ?? "FF01", obj["usage"]?.GetValue<string>() ?? "0001",
                    obj["queryHex"]?.GetValue<string>() ?? "", obj["reportLength"]?.GetValue<int>() ?? 65,
                    obj["timeoutMs"]?.GetValue<int>() ?? 350);
                await WriteJsonAsync(res, result.Success ? 200 : 400, result);
                return;
            }

            if (req.HttpMethod == "POST" && path == "/api/drivers")
            {
                var profile = JsonSerializer.Deserialize<DriverProfile>(await ReadBodyAsync(req), _jsonOpts);
                if (profile == null) { await WriteJsonAsync(res, 400, new { success = false, message = "Invalid driver JSON" }); return; }
                var (ok, msg, filePath) = _engine.InstallProfile(profile);
                await WriteJsonAsync(res, ok ? 200 : 400, new { success = ok, message = msg, filePath });
                return;
            }

            if (req.HttpMethod == "DELETE" && path.StartsWith("/api/drivers/"))
            {
                string id = path["/api/drivers/".Length..];
                bool removed = _engine.RemoveProfile(id);
                await WriteJsonAsync(res, removed ? 200 : 404, new { removed, id });
                return;
            }

            await WriteJsonAsync(res, 404, new { error = "Not found", path });
        }
        catch (Exception ex)
        {
            await WriteJsonAsync(res, 500, new { error = ex.Message });
        }
    }

    private static async Task<string> ReadBodyAsync(HttpListenerRequest req)
    {
        using var reader = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8);
        return await reader.ReadToEndAsync();
    }

    private async Task WriteJsonAsync(HttpListenerResponse res, int statusCode, object payload)
    {
        res.StatusCode = statusCode;
        res.ContentType = "application/json; charset=utf-8";
        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload, _jsonOpts));
        res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes);
        res.Close();
    }

    public void Dispose()
    {
        IsRunning = false;
        _cts?.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
    }
}
