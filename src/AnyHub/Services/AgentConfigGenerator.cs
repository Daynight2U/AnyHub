using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AnyHub.Services;

public static class AgentConfigGenerator
{
    public static string GetExePath() =>
        Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "AnyHub.exe");

    public static string GetAntigravityConfigPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".gemini", "config", "mcp_config.json");

    public static string GetCodexConfigPath() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex", "config.toml");

    public static bool IsAntigravityInstalled()
    {
        try
        {
            string path = GetAntigravityConfigPath();
            if (!File.Exists(path)) return false;
            string raw = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (string.IsNullOrEmpty(raw)) return false;
            var root = JsonNode.Parse(raw)?.AsObject();
            return root?["mcpServers"]?["anyhub"] != null;
        }
        catch { return false; }
    }

    public static bool IsCodexInstalled()
    {
        try
        {
            string path = GetCodexConfigPath();
            if (!File.Exists(path)) return false;
            return File.ReadAllText(path, Encoding.UTF8).Contains("[mcp_servers.anyhub]", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    public static (bool ok, string message) AutoInstallAntigravityConfig()
    {
        try
        {
            string path = GetAntigravityConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            JsonObject root = File.Exists(path) && !string.IsNullOrWhiteSpace(File.ReadAllText(path, Encoding.UTF8))
                ? (JsonNode.Parse(File.ReadAllText(path, Encoding.UTF8))?.AsObject() ?? new JsonObject())
                : new JsonObject();

            var servers = root["mcpServers"] as JsonObject ?? new JsonObject();
            servers["anyhub"] = new JsonObject
            {
                ["command"] = GetExePath(),
                ["args"] = new JsonArray("--mcp")
            };
            root["mcpServers"] = servers;
            File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
            return (true, $"已一键写入 Antigravity 全局 MCP 配置: {path}");
        }
        catch (Exception ex) { return (false, $"写入失败: {ex.Message}"); }
    }

    public static (bool ok, string message) UninstallAntigravityConfig()
    {
        try
        {
            string path = GetAntigravityConfigPath();
            if (!File.Exists(path)) return (true, "未检测到配置文件");
            string raw = File.ReadAllText(path, Encoding.UTF8).Trim();
            if (string.IsNullOrEmpty(raw)) return (true, "配置文件为空");
            var root = JsonNode.Parse(raw)?.AsObject();
            if (root?["mcpServers"] is JsonObject servers && servers.Remove("anyhub"))
            {
                File.WriteAllText(path, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));
                return (true, "已从 Antigravity MCP 配置中移除 AnyHub");
            }
            return (true, "配置中未找到 AnyHub");
        }
        catch (Exception ex) { return (false, $"移除失败: {ex.Message}"); }
    }

    public static string BuildClaudeCodeCommand() =>
        $"claude mcp add anyhub -- \"{GetExePath()}\" --mcp";

    public static string BuildStandardMcpJson()
    {
        var doc = new
        {
            mcpServers = new Dictionary<string, object>
            {
                ["anyhub"] = new { command = GetExePath(), args = new[] { "--mcp" } }
            }
        };
        return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
    }

    public static string BuildCodexTomlSnippet()
    {
        string exe = GetExePath().Replace("\\", "\\\\");
        return $"""
[mcp_servers.anyhub]
command = "{exe}"
args = ["--mcp"]
""";
    }

    public static (bool ok, string message) AutoInstallCodexConfig()
    {
        try
        {
            string tomlPath = GetCodexConfigPath();
            Directory.CreateDirectory(Path.GetDirectoryName(tomlPath)!);
            string existing = File.Exists(tomlPath) ? File.ReadAllText(tomlPath, Encoding.UTF8) : string.Empty;
            if (existing.Contains("[mcp_servers.anyhub]", StringComparison.OrdinalIgnoreCase))
                return (true, $"Codex 配置中已存在 [mcp_servers.anyhub] ({tomlPath})");

            File.AppendAllText(tomlPath, "\n# AnyHub Universal Peripheral MCP Server\n" + BuildCodexTomlSnippet() + "\n", new UTF8Encoding(false));
            return (true, $"已自动写入 Codex CLI 配置: {tomlPath}");
        }
        catch (Exception ex) { return (false, $"写入 Codex 配置失败: {ex.Message}"); }
    }

    public static string BuildDeepSeekHarnessSnippet() => $$"""
# AnyHub × DeepSeek / OpenAI-Compatible Agent Harness (Python)
import requests
from openai import OpenAI

ANYHUB = "http://127.0.0.1:{{LocalApiServer.DefaultPort}}"
tools = requests.get(f"{ANYHUB}/api/openai-tools").json()["tools"]

client = OpenAI(api_key="YOUR_DEEPSEEK_API_KEY", base_url="https://api.deepseek.com")
# Pass `tools=tools` to client.chat.completions.create(model="deepseek-chat", ...)
# Route tool calls to:
#   anyhub_list_hid_devices  -> GET  /api/hid/scan
#   anyhub_probe_hid_feature -> POST /api/hid/probe-feature
#   anyhub_probe_hid_io      -> POST /api/hid/probe-io
#   anyhub_install_driver    -> POST /api/drivers
""";

    public static string BuildFirstRunPrompt() =>
        """
请通过 AnyHub MCP 工具帮我接入我电脑当前连接的所有无线外设（鼠标、键盘、耳机）：
1. 先调用 `anyhub_list_hid_devices` 扫描我本机所有 USB/HID 接口，识别出我的鼠标、键盘、耳机及其 VID:PID；
2. 对带私有接口（UsagePage 0xFFxx）的设备，优先研究公开协议并用 `anyhub_probe_hid_feature` 或 `anyhub_probe_hid_io` 安全探测真实电量与充电状态字节；
3. 对 2.4G 固件不支持上报百分比的设备，诚实配置 `presence-only` + `wiredPids` 有线充电自动识别 + `bluetoothKeywords` + `endurance` 续航追踪（耳机额外配置 `audioKeywords` 联动音量与实时频谱）；
4. 最后调用 `anyhub_install_driver` 帮我把驱动 JSON 热加载进 AnyHub！
""";
}
