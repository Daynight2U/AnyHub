using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AnyHub.Models;

namespace AnyHub.Services;

/// <summary>
/// Standard Model Context Protocol (MCP 2024-11-05) JSON-RPC 2.0 server over stdio.
/// Invoked via: AnyHub.exe --mcp
/// </summary>
public static class McpServer
{
    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    public static int RunStdio()
    {
        var inspector = new HidBusInspector();
        using var engine = new DriverEngine(enableWatcher: false);
        var bt = new BluetoothBatteryService();
        var audio = new AudioService();

        using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        while (true)
        {
            string? line = reader.ReadLine();
            if (line == null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var req = JsonNode.Parse(line)?.AsObject();
                if (req == null) continue;

                string method = req["method"]?.GetValue<string>() ?? string.Empty;
                JsonNode? idNode = req["id"]?.DeepClone();
                JsonObject? paramsObj = req["params"] as JsonObject;
                if (idNode == null) continue;

                JsonNode? response = method switch
                {
                    "initialize" => BuildResult(idNode, new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { tools = new { listChanged = false } },
                        serverInfo = new { name = "anyhub", version = "1.0.0" }
                    }),
                    "ping" => BuildResult(idNode, new { }),
                    "tools/list" => BuildResult(idNode, new { tools = GetToolDefinitions() }),
                    "tools/call" => HandleToolCall(idNode, paramsObj, inspector, engine, bt, audio),
                    _ => BuildError(idNode, -32601, $"Method not found: {method}")
                };

                if (response != null) writer.WriteLine(response.ToJsonString());
            }
            catch (Exception ex)
            {
                writer.WriteLine(BuildError(null, -32603, ex.Message).ToJsonString());
            }
        }
        return 0;
    }

    internal static JsonNode HandleToolCall(JsonNode idNode, JsonObject? paramsObj, HidBusInspector inspector, DriverEngine engine, BluetoothBatteryService bt, AudioService audio)
    {
        string toolName = paramsObj?["name"]?.GetValue<string>() ?? string.Empty;
        JsonObject args = paramsObj?["arguments"] as JsonObject ?? new JsonObject();

        try
        {
            if (toolName == "anyhub_list_drivers") engine.ReloadAll();
            object payload = toolName switch
            {
                "anyhub_list_hid_devices" => new
                {
                    vendorOnly = args["vendorOnly"]?.GetValue<bool>() ?? false,
                    devices = (args["vendorOnly"]?.GetValue<bool>() ?? false)
                        ? inspector.DiscoverAll().Where(d => d.UsagePageHex.StartsWith("0xFF", StringComparison.OrdinalIgnoreCase)).ToList()
                        : inspector.DiscoverAll()
                },
                "anyhub_probe_hid_feature" => engine.ProbeFeature(
                    args["vid"]?.GetValue<string>() ?? "",
                    args["pid"]?.GetValue<string>() ?? "",
                    args["usagePage"]?.GetValue<string>() ?? "FF00",
                    args["usage"]?.GetValue<string>() ?? "0001",
                    args["queryHex"]?.GetValue<string>() ?? "",
                    args["reportLength"]?.GetValue<int>() ?? 33,
                    args["responseDelayMs"]?.GetValue<int>() ?? 30,
                    args["handshakeHex"]?.GetValue<string>()),
                "anyhub_probe_hid_io" => engine.ProbeIo(
                    args["vid"]?.GetValue<string>() ?? "",
                    args["pid"]?.GetValue<string>() ?? "",
                    args["usagePage"]?.GetValue<string>() ?? "FF01",
                    args["usage"]?.GetValue<string>() ?? "0001",
                    args["queryHex"]?.GetValue<string>() ?? "",
                    args["reportLength"]?.GetValue<int>() ?? 65,
                    args["timeoutMs"]?.GetValue<int>() ?? 350),
                "anyhub_list_drivers" => new
                {
                    driversDirectory = engine.DriversDirectory,
                    drivers = engine.GetProfiles(),
                    liveDevices = engine.PollAllDevices(bt.GetConnectedBluetoothBatteries(), audio, new(), new(), 0, true, false, false, false, 0)
                },
                "anyhub_install_driver" => InstallDriverFromArgs(args, engine),
                "anyhub_remove_driver" => new
                {
                    removed = engine.RemoveProfile(args["id"]?.GetValue<string>() ?? ""),
                    id = args["id"]?.GetValue<string>() ?? ""
                },
                _ => throw new InvalidOperationException($"Unknown tool: {toolName}")
            };

            string text = JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true });
            return BuildResult(idNode, new { content = new[] { new { type = "text", text } } });
        }
        catch (Exception ex)
        {
            return BuildResult(idNode, new { isError = true, content = new[] { new { type = "text", text = $"Error: {ex.Message}" } } });
        }
    }

    private static object InstallDriverFromArgs(JsonObject args, DriverEngine engine)
    {
        var profile = JsonSerializer.Deserialize<DriverProfile>(args.ToJsonString(), JsonOpts)
                      ?? throw new InvalidOperationException("Invalid driver profile JSON");
        var (ok, msg, path) = engine.InstallProfile(profile);
        return new { success = ok, message = msg, filePath = path };
    }

    public static object[] GetToolDefinitions() =>
    [
        new
        {
            name = "anyhub_list_hid_devices",
            description = "Scan all USB/HID interfaces currently connected to the Windows PC (VID, PID, Manufacturer, Product, UsagePage, Usage, In/Out/Feature byte lengths). Call this first to identify the user's connected wireless mouse, keyboard, or headset.",
            inputSchema = new
            {
                type = "object",
                properties = new
                {
                    vendorOnly = new { type = "boolean", description = "If true, return only vendor-defined HID interfaces (UsagePage 0xFFxx)." }
                }
            }
        },
        new
        {
            name = "anyhub_probe_hid_feature",
            description = "Send a HID Feature Report (HidD_SetFeature + HidD_GetFeature) to a matched VID/PID/UsagePage/Usage interface and return raw response hex + candidate battery byte indices.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "vid", "pid", "queryHex" },
                properties = new
                {
                    vid = new { type = "string", description = "4-char hex VID, e.g. 046D" },
                    pid = new { type = "string", description = "4-char hex PID, e.g. C547" },
                    usagePage = new { type = "string", description = "Hex UsagePage, e.g. FF00" },
                    usage = new { type = "string", description = "Hex Usage, e.g. 0001" },
                    queryHex = new { type = "string", description = "Space-separated hex payload, supports {seq} placeholder" },
                    reportLength = new { type = "integer", description = "Feature report byte length (e.g. 33 or 65)" },
                    responseDelayMs = new { type = "integer", description = "Delay ms between SetFeature and GetFeature (default 30)" },
                    handshakeHex = new { type = "string", description = "Optional handshake feature packet hex" }
                }
            }
        },
        new
        {
            name = "anyhub_probe_hid_io",
            description = "Send a HID Output Report (WriteFile) and read back an Input Report (ReadFile with timeout) on a matched VID/PID/UsagePage/Usage interface.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "vid", "pid", "queryHex" },
                properties = new
                {
                    vid = new { type = "string" },
                    pid = new { type = "string" },
                    usagePage = new { type = "string" },
                    usage = new { type = "string" },
                    queryHex = new { type = "string" },
                    reportLength = new { type = "integer" },
                    timeoutMs = new { type = "integer" }
                }
            }
        },
        new
        {
            name = "anyhub_list_drivers",
            description = "List all installed JSON peripheral drivers in AnyHub along with live hardware telemetry.",
            inputSchema = new { type = "object", properties = new { } }
        },
        new
        {
            name = "anyhub_install_driver",
            description = "Install or update a hot-reloadable JSON peripheral driver in AnyHub (no recompile needed; running AnyHub UI immediately renders the device card and category-specific interactive test bench).",
            inputSchema = new
            {
                type = "object",
                required = new[] { "id", "name", "category", "protocol", "vid" },
                properties = new
                {
                    id = new { type = "string", description = "Unique slug, e.g. my-wireless-mouse" },
                    name = new { type = "string", description = "Display name" },
                    category = new { type = "string", @enum = new[] { "mouse", "keyboard", "headset", "gamepad", "other" } },
                    protocol = new { type = "string", @enum = new[] { "hid-feature-poll", "hid-io-poll", "presence-only" } },
                    vid = new { type = "string" },
                    wiredPids = new { type = "array", items = new { type = "string" } },
                    donglePids = new { type = "array", items = new { type = "string" } },
                    usagePage = new { type = "string" },
                    usage = new { type = "string" },
                    reportLength = new { type = "integer" },
                    handshakeHex = new { type = "string" },
                    queryHex = new { type = "string" },
                    responseDelayMs = new { type = "integer" },
                    verifyOffset = new { type = "integer" },
                    verifyByteHex = new { type = "string" },
                    batteryByte = new { type = "integer" },
                    batteryScale = new { type = "number" },
                    chargingByte = new { type = "integer" },
                    chargingValues = new { type = "array", items = new { type = "integer" } },
                    fullValues = new { type = "array", items = new { type = "integer" } },
                    modelAsciiOffset = new { type = "integer" },
                    modelAsciiLen = new { type = "integer" },
                    rfAddrOffset = new { type = "integer" },
                    wiredAutoCharge = new { type = "boolean" },
                    bluetoothKeywords = new { type = "array", items = new { type = "string" } },
                    audioKeywords = new { type = "array", items = new { type = "string" } },
                    endurance = new
                    {
                        type = "object",
                        properties = new
                        {
                            batteryMah = new { type = "integer" },
                            hoursRgbOn = new { type = "number" },
                            hoursRgbOff = new { type = "number" },
                            chargeHours = new { type = "number" }
                        }
                    },
                    notes = new { type = "string" },
                    author = new { type = "string" }
                }
            }
        },
        new
        {
            name = "anyhub_remove_driver",
            description = "Remove an installed JSON driver by its id.",
            inputSchema = new
            {
                type = "object",
                required = new[] { "id" },
                properties = new { id = new { type = "string" } }
            }
        }
    ];

    private static JsonObject BuildResult(JsonNode idNode, object result) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idNode,
        ["result"] = JsonSerializer.SerializeToNode(result)
    };

    private static JsonObject BuildError(JsonNode? idNode, int code, string message) => new()
    {
        ["jsonrpc"] = "2.0",
        ["id"] = idNode,
        ["error"] = new JsonObject { ["code"] = code, ["message"] = message }
    };
}
