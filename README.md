<div align="center">
  <br />
  <img src="src/AnyHub/assets/logo.png" width="76" height="76" alt="AnyHub" />
  <h1>AnyHub</h1>
  <p>一个开源的 Windows 无线外设控制面板</p>
  <p>
    <a href="#下载">下载</a> &nbsp;·&nbsp;
    <a href="#工作方式">工作方式</a> &nbsp;·&nbsp;
    <a href="#接入-agent">接入 Agent</a> &nbsp;·&nbsp;
    <a href="#驱动格式">驱动格式</a> &nbsp;·&nbsp;
    <a href="#构建">构建</a>
  </p>
  <br />
</div>

<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/overview-dark.png" />
    <source media="(prefers-color-scheme: light)" srcset="docs/screenshots/overview-light.png" />
    <img src="docs/screenshots/overview-light.png" width="100%" alt="AnyHub 设备总览" />
  </picture>
</p>

<br />

桌上的无线鼠标、键盘和耳机往往来自不同厂商，要么各自挂一个常驻后台的驱动，要么干脆不提供电量显示。

**AnyHub** 只保留控制面板和底层硬件通信。仓库里不内置任何具体型号的设备代码——连上你平时在用的 AI 工具，让它扫描本机 USB/HID 接口并写一份 JSON 放进驱动目录，设备就会直接出现在界面里。

<br />

## 工作方式

首次打开且尚未添加设备时，界面会停留在引导页。完成一次 Agent 连接并把首屏提示词发过去，AI 探测完接口并写入驱动 JSON 后，窗口会自动切入设备总览，全程不需要重新编译或重启。

<p align="center">
  <img src="docs/screenshots/onboarding-light.png" width="100%" alt="首次打开 AI 接入引导" />
</p>

<br />

## 硬件实测

点进任意设备，会按设备类型展开对应的底层监测与交互测试台。

#### 鼠标

<p align="center">
  <img src="docs/screenshots/bench-mouse.png" width="100%" alt="鼠标实时回报率与微动测试" />
</p>

<p align="center"><sub>HID 电量直读 · 7 分区按键与微动双击检测 · Win32 Raw Input 实时回报率曲线与原始报文高亮</sub></p>

<br />

#### 键盘

<p align="center">
  <img src="docs/screenshots/bench-keyboard.png" width="100%" alt="键盘全键位无冲测试" />
</p>

<p align="center"><sub>98% 全键位实时触发矩阵 · 无冲与连击检测 · 有线充电自动识别与续航追踪</sub></p>

<br />

#### 耳机

<p align="center">
  <img src="docs/screenshots/bench-headset.png" width="100%" alt="耳机双声道实时频谱与声场测试" />
</p>

<p align="center"><sub>Windows CoreAudio 音量联动 · 60fps 左右声道实时频谱 · 左右声道、声场扫描与低频下潜测试</sub></p>

<br />

## 外观

提供三套独立配色的界面风格，可在设置中随时切换，并同步作用于桌面迷你悬浮条。窗口支持自由缩放、系统托盘常驻与 USB 热插拔即时刷新。

<table>
  <tr>
    <td align="center" width="33.3%">
      <a href="docs/screenshots/overview-light.png">
        <img src="docs/screenshots/overview-light.png" alt="极简白" />
      </a>
      <br />
      <sub>极简白</sub>
    </td>
    <td align="center" width="33.3%">
      <a href="docs/screenshots/overview-dark.png">
        <img src="docs/screenshots/overview-dark.png" alt="极简黑" />
      </a>
      <br />
      <sub>极简黑</sub>
    </td>
    <td align="center" width="33.3%">
      <a href="docs/screenshots/overview-glass.png">
        <img src="docs/screenshots/overview-glass.png" alt="液态玻璃" />
      </a>
      <br />
      <sub>液态玻璃</sub>
    </td>
  </tr>
</table>

<br />

## 下载

前往 [Releases](https://github.com/Daynight2U/AnyHub/releases) 获取最新编译包：

| 版本 | 文件 | 说明 |
| :--- | :--- | :--- |
| **安装版** | `AnyHub-v1.0.0-win-x64-Setup.exe` | 无需管理员权限，自动创建快捷方式与系统卸载项 |
| **便携版** | `AnyHub-v1.0.0-win-x64-portable.zip` | 解压即运行，配置与驱动存放在本地用户目录 |

<sub>适用于 Windows 10 / 11 (x64)，依赖系统自带的 Microsoft Edge WebView2 Runtime。</sub>

<br />

## 接入 Agent

AnyHub 内置标准 stdio MCP 服务（`AnyHub.exe --mcp`）与本地 HTTP 接口（`http://127.0.0.1:47832`）。

- **Antigravity / Codex CLI** — 在首屏点击对应卡片的一键写入即可自动配置。
- **Claude Code** — 在终端执行首屏复制的注册命令：
  ```bash
  claude mcp add anyhub -- "C:\Path\To\AnyHub.exe" --mcp
  ```
- **WorkBuddy / Cursor / Windsurf / Cline** — 在首屏复制标准 `mcpServers` JSON 粘贴到对应配置中。
- **DeepSeek 及 OpenAI 兼容客户端** — 直接读取 `GET http://127.0.0.1:47832/api/openai-tools` 获取函数定义。

已暴露的 6 个硬件工具：

| 工具名 | 作用 |
| :--- | :--- |
| `anyhub_list_hid_devices` | 枚举当前接入的全部 USB/HID 接口与报文长度 |
| `anyhub_probe_hid_feature` | 发送 Feature Report 并返回原始响应与候选电量字节 |
| `anyhub_probe_hid_io` | 通过 Output / Input Report 试探读写响应 |
| `anyhub_list_drivers` | 读取当前已加载的驱动与实时设备状态 |
| `anyhub_install_driver` | 写入驱动 JSON 并触发界面热重载 |
| `anyhub_remove_driver` | 按 ID 移除指定外置驱动 |

<br />

## 驱动格式

所有外置驱动保存在 `%LOCALAPPDATA%\AnyHub\drivers\*.json`，增删改文件后由引擎自动重载。[`examples/drivers/`](examples/drivers) 目录中提供了鼠标、耳机与键盘的通用模板。

```json
{
  "id": "example-wireless-mouse",
  "name": "Aero M1",
  "category": "mouse",
  "protocol": "hid-feature-poll",
  "vid": "1A01",
  "wiredPids": ["2001"],
  "donglePids": ["2002"],
  "usagePage": "FF00",
  "usage": "0001",
  "reportLength": 33,
  "queryHex": "0C 01 20 00 {seq}",
  "batteryByte": 18,
  "chargingByte": 19,
  "wiredAutoCharge": true
}
```

支持的 `category` 包括 `mouse`、`keyboard`、`headset`、`gamepad`、`other`；`protocol` 支持 `hid-feature-poll`、`hid-io-poll` 与 `presence-only`。对于 2.4G 固件不上报电量的设备，可配合 `wiredAutoCharge`、`bluetoothKeywords`、`audioKeywords` 与 `endurance` 完成有线充电识别、蓝牙直读与续航估算。

<br />

## 构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)（Windows）：

```powershell
# 运行开发版
dotnet run --project src\AnyHub\AnyHub.csproj

# 打包便携版 ZIP 与 Windows 安装版 EXE（输出至 dist/）
.\scripts\build-release.ps1 -Version "1.0.0"
```

<br />

---

<p align="center">
  <sub><a href="LICENSE">MIT License</a> · AnyHub</sub>
</p>
