using System.Runtime.InteropServices;
using System.Text;

namespace AnyHub.Services;

public sealed class DiscoveredHidInterface
{
    public string Vid { get; set; } = string.Empty;
    public string Pid { get; set; } = string.Empty;
    public string Manufacturer { get; set; } = string.Empty;
    public string Product { get; set; } = string.Empty;
    public string UsagePageHex { get; set; } = string.Empty;
    public string UsageHex { get; set; } = string.Empty;
    public int InputLen { get; set; }
    public int OutputLen { get; set; }
    public int FeatureLen { get; set; }
    public string Path { get; set; } = string.Empty;
}

public sealed class HidBusInspector
{
    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA { public int cbSize; public Guid InterfaceClassGuid; public int Flags; public IntPtr Reserved; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES { public int Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage; public ushort UsagePage;
        public ushort InputReportByteLength; public ushort OutputReportByteLength; public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes; public ushort NumberInputButtonCaps; public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices; public ushort NumberOutputButtonCaps; public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices; public ushort NumberFeatureButtonCaps; public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll")] private static extern void HidD_GetHidGuid(out Guid hidGuid);
    [DllImport("hid.dll", SetLastError = true)] private static extern bool HidD_GetAttributes(IntPtr h, ref HIDD_ATTRIBUTES a);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] private static extern bool HidD_GetProductString(IntPtr h, StringBuilder buf, int len);
    [DllImport("hid.dll", CharSet = CharSet.Unicode)] private static extern bool HidD_GetManufacturerString(IntPtr h, StringBuilder buf, int len);
    [DllImport("hid.dll")] private static extern bool HidD_GetPreparsedData(IntPtr h, out IntPtr ppd);
    [DllImport("hid.dll")] private static extern bool HidD_FreePreparsedData(IntPtr ppd);
    [DllImport("hid.dll")] private static extern int HidP_GetCaps(IntPtr ppd, out HIDP_CAPS caps);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern IntPtr SetupDiGetClassDevs(ref Guid g, IntPtr e, IntPtr hw, int f);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiEnumDeviceInterfaces(IntPtr set, IntPtr dev, ref Guid g, int idx, ref SP_DEVICE_INTERFACE_DATA data);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr set, ref SP_DEVICE_INTERFACE_DATA data, IntPtr buf, int size, out int req, IntPtr dev);
    [DllImport("setupapi.dll", SetLastError = true)] private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] private static extern IntPtr CreateFile(string name, uint access, uint share, IntPtr sa, uint disp, uint flags, IntPtr tmpl);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr h);

    public List<DiscoveredHidInterface> DiscoverAll()
    {
        var list = new List<DiscoveredHidInterface>();
        HidD_GetHidGuid(out var hidGuid);
        IntPtr set = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, 0x12);
        if (set == new IntPtr(-1)) return list;

        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int req, IntPtr.Zero);
                if (req <= 0) continue;

                IntPtr buf = Marshal.AllocHGlobal(req);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(set, ref data, buf, req, out _, IntPtr.Zero)) continue;
                    string path = Marshal.PtrToStringUni(IntPtr.Add(buf, 4)) ?? string.Empty;

                    IntPtr h = CreateFile(path, 0, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
                    if (h == new IntPtr(-1)) continue;
                    try
                    {
                        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                        if (!HidD_GetAttributes(h, ref attr)) continue;

                        var prod = new StringBuilder(256);
                        var mfg = new StringBuilder(256);
                        HidD_GetProductString(h, prod, prod.Capacity);
                        HidD_GetManufacturerString(h, mfg, mfg.Capacity);

                        HIDP_CAPS caps = default;
                        if (HidD_GetPreparsedData(h, out IntPtr ppd))
                        {
                            HidP_GetCaps(ppd, out caps);
                            HidD_FreePreparsedData(ppd);
                        }

                        list.Add(new DiscoveredHidInterface
                        {
                            Vid = $"{attr.VendorID:X4}",
                            Pid = $"{attr.ProductID:X4}",
                            Manufacturer = mfg.ToString().Trim(),
                            Product = prod.ToString().Trim(),
                            UsagePageHex = $"0x{caps.UsagePage:X4}",
                            UsageHex = $"0x{caps.Usage:X4}",
                            InputLen = caps.InputReportByteLength,
                            OutputLen = caps.OutputReportByteLength,
                            FeatureLen = caps.FeatureReportByteLength,
                            Path = path
                        });
                    }
                    finally { CloseHandle(h); }
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }

        return list
            .OrderByDescending(x => x.UsagePageHex.StartsWith("0xFF", StringComparison.OrdinalIgnoreCase))
            .ThenBy(x => x.Vid)
            .ThenBy(x => x.Pid)
            .ToList();
    }

    public string BuildAiReverseEngineeringReport(string driversDir)
    {
        var all = DiscoverAll();
        var sb = new StringBuilder();
        sb.AppendLine("# AnyHub — USB/HID 外设接口采集报告");
        sb.AppendLine();
        sb.AppendLine("请根据以下我电脑上实时扫描到的 HID 接口信息，使用 AnyHub 的 MCP 工具（`anyhub_probe_hid_feature` / `anyhub_probe_hid_io` / `anyhub_install_driver`）或直接写入 JSON 文件到驱动目录，为我的外设创建热加载驱动：");
        sb.AppendLine($"- 驱动目录：`{driversDir}`");
        sb.AppendLine();
        sb.AppendLine("## 1. 厂商私有 HID 通道 (UsagePage 0xFFxx)");
        sb.AppendLine("| VID:PID | 厂商 | 产品名 | UsagePage | Usage | In | Out | Feature |");
        sb.AppendLine("|---|---|---|---|---|---|---|---|");
        foreach (var d in all.Where(x => x.UsagePageHex.StartsWith("0xFF", StringComparison.OrdinalIgnoreCase)))
        {
            sb.AppendLine($"| `{d.Vid}:{d.Pid}` | {d.Manufacturer} | {d.Product} | `{d.UsagePageHex}` | `{d.UsageHex}` | {d.InputLen} | {d.OutputLen} | {d.FeatureLen} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 2. 全部 HID 接口清单");
        sb.AppendLine("| VID:PID | 厂商 | 产品名 | UsagePage | Usage | In/Out/Feat |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var d in all)
        {
            sb.AppendLine($"| `{d.Vid}:{d.Pid}` | {d.Manufacturer} | {d.Product} | `{d.UsagePageHex}` | `{d.UsageHex}` | {d.InputLen}/{d.OutputLen}/{d.FeatureLen} |");
        }
        return sb.ToString();
    }
}
