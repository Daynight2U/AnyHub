using System.Runtime.InteropServices;

namespace AnyHub.Services;

public sealed class BluetoothBatteryReading
{
    public string DeviceName { get; set; } = string.Empty;
    public int BatteryPercent { get; set; }
}

public sealed class BluetoothBatteryService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY { public Guid fmtid; public uint pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA { public int cbSize; public Guid ClassGuid; public uint DevInst; public IntPtr Reserved; }

    private const int DIGCF_PRESENT = 0x02;
    private const int DIGCF_ALLCLASSES = 0x04;

    private static readonly DEVPROPKEY DEVPKEY_NAME = new() { fmtid = new Guid("B725F130-47EF-101A-A5F1-02608C9EEBAC"), pid = 10 };
    private static readonly DEVPROPKEY DEVPKEY_BLUETOOTH_BATTERY = new() { fmtid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5"), pid = 2 };

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(IntPtr classGuid, string? enumerator, IntPtr hwndParent, int flags);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInfo(IntPtr set, uint idx, ref SP_DEVINFO_DATA data);
    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr set);
    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceProperty(IntPtr set, ref SP_DEVINFO_DATA data, ref DEVPROPKEY key, out uint propType, byte[]? buf, int size, out int req, uint flags);

    public List<BluetoothBatteryReading> GetConnectedBluetoothBatteries()
    {
        var results = new List<BluetoothBatteryReading>();
        foreach (var enumerator in new[] { "BTHENUM", "BTHLEDEVICE" })
        {
            IntPtr set = SetupDiGetClassDevs(IntPtr.Zero, enumerator, IntPtr.Zero, DIGCF_PRESENT | DIGCF_ALLCLASSES);
            if (set == new IntPtr(-1)) continue;
            try
            {
                var devData = new SP_DEVINFO_DATA { cbSize = Marshal.SizeOf<SP_DEVINFO_DATA>() };
                for (uint i = 0; SetupDiEnumDeviceInfo(set, i, ref devData); i++)
                {
                    var batKey = DEVPKEY_BLUETOOTH_BATTERY;
                    byte[] batBuf = new byte[4];
                    if (SetupDiGetDeviceProperty(set, ref devData, ref batKey, out _, batBuf, batBuf.Length, out int batLen, 0) && batLen >= 1)
                    {
                        int pct = batBuf[0];
                        if (pct >= 0 && pct <= 100)
                        {
                            string name = ReadStringProp(set, ref devData, DEVPKEY_NAME);
                            if (!string.IsNullOrWhiteSpace(name))
                                results.Add(new BluetoothBatteryReading { DeviceName = name, BatteryPercent = pct });
                        }
                    }
                }
            }
            finally { SetupDiDestroyDeviceInfoList(set); }
        }
        return results;
    }

    private static string ReadStringProp(IntPtr set, ref SP_DEVINFO_DATA devData, DEVPROPKEY key)
    {
        SetupDiGetDeviceProperty(set, ref devData, ref key, out _, null, 0, out int reqSize, 0);
        if (reqSize <= 2) return string.Empty;
        byte[] buf = new byte[reqSize];
        if (!SetupDiGetDeviceProperty(set, ref devData, ref key, out _, buf, buf.Length, out _, 0)) return string.Empty;
        return System.Text.Encoding.Unicode.GetString(buf).TrimEnd('\0');
    }
}
