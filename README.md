<div align="center">
  <img src="src/AnyHub/assets/logo.png" width="96" height="96" alt="AnyHub Logo" />
  <h1>ANYHUB</h1>
  <p><b>AI-Native Universal Wireless Peripheral Hub for Windows</b></p>
  <p>开源纯净外壳 · 连接任意 AI Agent，零编译热加载你的无线鼠标、键盘与耳机驱动</p>

  <p>
    <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20x64-111317?style=flat-square" />
    <img src="https://img.shields.io/badge/.NET-8.0%20WPF%20%2B%20WebView2-059669?style=flat-square" />
    <img src="https://img.shields.io/badge/Protocol-MCP%202024--11--05%20%7C%20OpenAI%20Tools-0284c7?style=flat-square" />
    <img src="https://img.shields.io/badge/License-MIT-545b69?style=flat-square" />
  </p>
</div>

---

## 为什么做 AnyHub？

桌面上每个无线外设（鼠标、机械键盘、2.4G 耳机）都要装一套臃肿的厂商软件，甚至很多高性价比外设根本不提供电量显示驱动。

**AnyHub 的核心理念很简单：只开源一个极简、现代、高帧率的通用桌面外壳，把「写驱动」这件事交给你的 AI Agent。**

- **零写死设备（Pure Shell）**：代码仓库不包含任何绑定个人的设备型号或私有协议。
- **首屏 AI 接入引导**：首次打开且未安装任何设备时，第一屏直接引导你连接 **Antigravity / Claude Code / Codex CLI / WorkBuddy / Cursor / Windsurf / DeepSeek**，一键复制首句指令即可让 AI 自动扫描 USB/HID 总线并生成 JSON 驱动。
- **零编译热加载**：驱动以声明式 JSON 存放在 `%LOCALAPPDATA%\AnyHub\drivers\*.json`。AI 调用 `anyhub_install_driver` 后 **0.5 秒内自动热重载**并切换为设备控制面板，无需重启、无需编译 C#。
- **硬件级实测工作台**：
  - **鼠标**：7 分区实时按键点亮 SVG + 微动双击检测（`<70ms`）+ Win32 Raw Input 真实回报率（Hz）实时示波器 + 33B/65B 原始 HID 报文高亮。
  - **键盘**：98% 全键 Win32 Raw Input 实时矩阵（NKRO 无冲计数 + `<35ms` 连击检测）+ 大小写/小键盘锁定指示 + 有线自动充电检测。
  - **耳机**：Windows CoreAudio 音量/静音联动 + **60fps 32 段真实左右声道实时频谱** + 左/右声道/声场扫描/低频下潜 Web Audio 测试。
- **现代桌面体验**：原生 Win11 圆角无边框可自由拉伸窗口、零闪烁几何启动动画、系统托盘常驻 + 桌面迷你悬浮胶囊、USB 热插拔秒级响应、三套独立打磨主题（**极简白 / 极简黑 / 液态玻璃**）。

---

## 下载与安装

前往 [Releases](https://github.com/Daynight2U/AnyHub/releases) 下载对应版本：

| 发行版 | 文件名 | 适用场景 |
| --- | --- | --- |
| **Windows 安装版** | `AnyHub-v1.0.0-win-x64-Setup.exe` | 推荐日常使用：无需管理员权限，自动创建开始菜单/桌面快捷方式、支持开机自启与系统「已安装的应用」标准卸载 |
| **免安装便携版** | `AnyHub-v1.0.0-win-x64-portable.zip` | 解压即用，适合 U 盘携带或绿色部署 |

> 运行前提：Windows 10 / 11 (x64)，系统需具备 Microsoft Edge WebView2 Runtime（Win11 已自带）。

---

## 2 步接入你的 AI Agent

打开 AnyHub 首屏后，按页面引导完成以下两步：

### Step 1 · 选择并连接你的 AI 助手

- **Antigravity**：在首屏点击「一键接入」，自动写入 `~/.gemini/config/mcp_config.json`。
- **Claude Code**：点击复制终端命令并执行：
  ```bash
  claude mcp add anyhub -- "C:\Path\To\AnyHub.exe" --mcp
  ```
- **Codex CLI**：在首屏点击「一键写入」，自动追加 `[mcp_servers.anyhub]` 至 `~/.codex/config.toml`。
- **WorkBuddy / Cursor / Windsurf / Cline**：一键复制标准 `mcpServers` JSON 配置。
- **DeepSeek / 任意 OpenAI-Compatible Agent Harness**：AnyHub 运行时自动在本地 `http://127.0.0.1:47832` 暴露 `/api/openai-tools`、`/api/hid/scan`、`/api/hid/probe-feature`、`/api/hid/probe-io` 与 `/api/drivers`。

### Step 2 · 发送首句引导指令给 AI

直接点击首屏「一键复制 AI 接入指令」发给你的 AI Agent，AI 会自动调用以下 6 个标准工具完成硬件扫描、安全探测与驱动热加载：

| MCP 工具名 | 功能说明 |
| --- | --- |
| `anyhub_list_hid_devices` | 扫描本机全部 USB/HID 接口（VID/PID、厂商、UsagePage、报文长度） |
| `anyhub_probe_hid_feature` | 发送 HID Feature Report（`SetFeature` + `GetFeature`）探测电量字节 |
| `anyhub_probe_hid_io` | 发送 HID Output Report 并带超时读取 Input Report |
| `anyhub_list_drivers` | 查看当前已安装的 JSON 驱动与实时硬件状态 |
| `anyhub_install_driver` | 写入并实时热加载驱动 JSON 到 `%LOCALAPPDATA%\AnyHub\drivers\` |
| `anyhub_remove_driver` | 按 `id` 卸载指定外置驱动 |

---

## 驱动 JSON 规范

可在 [`examples/drivers/`](examples/drivers) 查看鼠标、耳机、键盘的完整通用模板。最小示例：

```json
{
  "id": "my-wireless-mouse",
  "name": "My 2.4G Mouse",
  "category": "mouse",
  "protocol": "hid-feature-poll",
  "vid": "1234",
  "wiredPids": ["0001"],
  "donglePids": ["0002"],
  "usagePage": "FF00",
  "usage": "0001",
  "reportLength": 33,
  "queryHex": "0C 01 20 00 {seq}",
  "batteryByte": 18,
  "chargingByte": 19,
  "wiredAutoCharge": true
}
```

- `category`：`mouse` | `keyboard` | `headset` | `gamepad` | `other`
- `protocol`：`hid-feature-poll` | `hid-io-poll` | `presence-only`
- 支持 `bluetoothKeywords`（自动读取 Windows 蓝牙电量）、`audioKeywords`（耳机 CoreAudio 音量与 60fps 频谱联动）、`endurance`（对 2.4G 固件不上报电量的设备提供续航追踪模型）。

---

## 从源码构建

需要 **.NET 8 SDK (Windows)**：

```powershell
# 开发编译运行
dotnet run --project src\AnyHub\AnyHub.csproj

# 一键打包便携版 ZIP + 原生安装版 Setup EXE（输出到 dist/）
.\scripts\build-release.ps1 -Version "1.0.0"
```

## License

[MIT License](LICENSE)
