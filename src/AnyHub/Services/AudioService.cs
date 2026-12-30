using System.Runtime.InteropServices;

namespace AnyHub.Services;

public sealed class AudioEndpointInfo
{
    public bool Found { get; set; }
    public string EndpointName { get; set; } = "未检测到匹配音频通道";
    public int VolumePercent { get; set; }
    public bool IsMuted { get; set; }
    public double PeakLevel { get; set; }
    public bool IsDefaultPlayback { get; set; }
}

/// <summary>
/// Device-agnostic Windows CoreAudio endpoint monitor and controller.
/// Matches active playback endpoints dynamically via a driver's audioKeywords[] (or falls back to default output).
/// </summary>
public sealed class AudioService
{
    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");
    private static readonly Guid IID_IAudioMeterInformation = new("C02216F6-8C67-4B5B-9D00-D008E73E0064");
    private static readonly PROPERTYKEY PKEY_Device_FriendlyName = new(new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"), 14);

    private const int eRender = 0;
    private const int eConsole = 0;
    private const int DEVICE_STATE_ACTIVE = 0x00000001;
    private const int STGM_READ = 0;
    private const int CLSCTX_ALL = 23;

    [StructLayout(LayoutKind.Sequential)]
    private struct PROPERTYKEY { public Guid fmtid; public uint pid; public PROPERTYKEY(Guid g, uint p) { fmtid = g; pid = p; } }

    [StructLayout(LayoutKind.Explicit)]
    private struct PROPVARIANT
    {
        [FieldOffset(0)] public ushort vt;
        [FieldOffset(8)] public IntPtr pwszVal;
        public string? AsString() => vt == 31 && pwszVal != IntPtr.Zero ? Marshal.PtrToStringUni(pwszVal) : null;
    }

    [DllImport("ole32.dll")] private static extern int PropVariantClear(ref PROPVARIANT pvar);

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IMMDeviceCollection ppDevices);
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCollection
    {
        int GetCount(out uint pcDevices);
        int Item(uint nDevice, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        int Activate(ref Guid iid, int dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
        int OpenPropertyStore(int stgmAccess, out IPropertyStore ppProperties);
        int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        int GetState(out int pdwState);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IPropertyStore
    {
        int GetCount(out uint cProps);
        int GetAt(uint iProp, out PROPERTYKEY pkey);
        int GetValue(ref PROPERTYKEY key, out PROPVARIANT pv);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(IntPtr pNotify);
        int UnregisterControlChangeNotify(IntPtr pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        int GetPeakValue(out float pfPeak);
        int GetMeteringChannelCount(out uint pnChannelCount);
        int GetChannelsPeakValues(uint u32ChannelCount, [Out, MarshalAs(UnmanagedType.LPArray, SizeParamIndex = 0)] float[] afPeakValues);
    }

    private static (IMMDevice? device, string name, bool isDefault) FindMatchingEndpoint(IReadOnlyList<string>? keywords)
    {
        var enumeratorType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
        if (enumeratorType == null) return (null, string.Empty, false);

        var enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
        if (enumerator == null) return (null, string.Empty, false);

        string? defaultId = null;
        IMMDevice? defaultDev = null;
        if (enumerator.GetDefaultAudioEndpoint(eRender, eConsole, out var defDev) == 0 && defDev != null)
        {
            defDev.GetId(out defaultId);
            defaultDev = defDev;
        }

        // If no keywords provided, use Windows default playback endpoint
        if (keywords == null || keywords.Count == 0)
        {
            Marshal.ReleaseComObject(enumerator);
            if (defaultDev == null) return (null, string.Empty, false);
            return (defaultDev, GetFriendlyName(defaultDev), true);
        }

        IMMDevice? fallbackMatch = null;
        string fallbackName = string.Empty;

        if (enumerator.EnumAudioEndpoints(eRender, DEVICE_STATE_ACTIVE, out var collection) == 0 && collection != null)
        {
            collection.GetCount(out uint count);
            for (uint i = 0; i < count; i++)
            {
                if (collection.Item(i, out var dev) != 0 || dev == null) continue;
                string name = GetFriendlyName(dev);
                dev.GetId(out string id);

                bool isMatch = keywords.Any(kw => !string.IsNullOrWhiteSpace(kw) && name.Contains(kw, StringComparison.OrdinalIgnoreCase));
                if (isMatch)
                {
                    bool isDef = string.Equals(id, defaultId, StringComparison.OrdinalIgnoreCase);
                    if (isDef)
                    {
                        if (fallbackMatch != null) Marshal.ReleaseComObject(fallbackMatch);
                        if (defaultDev != null) Marshal.ReleaseComObject(defaultDev);
                        Marshal.ReleaseComObject(collection);
                        Marshal.ReleaseComObject(enumerator);
                        return (dev, name, true);
                    }
                    if (fallbackMatch == null)
                    {
                        fallbackMatch = dev;
                        fallbackName = name;
                        continue;
                    }
                }
                Marshal.ReleaseComObject(dev);
            }
            Marshal.ReleaseComObject(collection);
        }

        if (defaultDev != null) Marshal.ReleaseComObject(defaultDev);
        Marshal.ReleaseComObject(enumerator);
        return (fallbackMatch, fallbackName, false);
    }

    private static string GetFriendlyName(IMMDevice dev)
    {
        if (dev.OpenPropertyStore(STGM_READ, out var store) != 0 || store == null) return string.Empty;
        try
        {
            var key = PKEY_Device_FriendlyName;
            if (store.GetValue(ref key, out var pv) == 0)
            {
                try { return pv.AsString() ?? string.Empty; }
                finally { PropVariantClear(ref pv); }
            }
            return string.Empty;
        }
        finally { Marshal.ReleaseComObject(store); }
    }

    public AudioEndpointInfo GetAudioInfo(IReadOnlyList<string>? keywords)
    {
        var info = new AudioEndpointInfo();
        try
        {
            var (dev, name, isDefault) = FindMatchingEndpoint(keywords);
            if (dev == null) return info;
            try
            {
                info.Found = true;
                info.EndpointName = name;
                info.IsDefaultPlayback = isDefault;

                var volIid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref volIid, CLSCTX_ALL, IntPtr.Zero, out var volObj) == 0 && volObj is IAudioEndpointVolume vol)
                {
                    try
                    {
                        if (vol.GetMasterVolumeLevelScalar(out float scalar) == 0)
                            info.VolumePercent = (int)Math.Round(Math.Clamp(scalar, 0f, 1f) * 100);
                        if (vol.GetMute(out bool muted) == 0)
                            info.IsMuted = muted;
                    }
                    finally { Marshal.ReleaseComObject(vol); }
                }

                var meterIid = IID_IAudioMeterInformation;
                if (dev.Activate(ref meterIid, CLSCTX_ALL, IntPtr.Zero, out var meterObj) == 0 && meterObj is IAudioMeterInformation meter)
                {
                    try
                    {
                        if (meter.GetPeakValue(out float peak) == 0)
                            info.PeakLevel = Math.Clamp(peak, 0f, 1f);
                    }
                    finally { Marshal.ReleaseComObject(meter); }
                }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { }
        return info;
    }

    public (double peak, double left, double right) GetFastStereoPeak(IReadOnlyList<string>? keywords)
    {
        try
        {
            var (dev, _, _) = FindMatchingEndpoint(keywords);
            if (dev == null) return (0, 0, 0);
            try
            {
                var meterIid = IID_IAudioMeterInformation;
                if (dev.Activate(ref meterIid, CLSCTX_ALL, IntPtr.Zero, out var meterObj) == 0 && meterObj is IAudioMeterInformation meter)
                {
                    try
                    {
                        float peak = 0f;
                        meter.GetPeakValue(out peak);
                        float left = peak, right = peak;
                        if (meter.GetMeteringChannelCount(out uint ch) == 0 && ch >= 2)
                        {
                            var arr = new float[ch];
                            if (meter.GetChannelsPeakValues(ch, arr) == 0)
                            {
                                left = arr[0];
                                right = arr[1];
                            }
                        }
                        return (Math.Clamp(peak, 0f, 1f), Math.Clamp(left, 0f, 1f), Math.Clamp(right, 0f, 1f));
                    }
                    finally { Marshal.ReleaseComObject(meter); }
                }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { }
        return (0, 0, 0);
    }

    public bool SetVolume(IReadOnlyList<string>? keywords, int percent)
    {
        try
        {
            var (dev, _, _) = FindMatchingEndpoint(keywords);
            if (dev == null) return false;
            try
            {
                var volIid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref volIid, CLSCTX_ALL, IntPtr.Zero, out var volObj) == 0 && volObj is IAudioEndpointVolume vol)
                {
                    try { return vol.SetMasterVolumeLevelScalar(Math.Clamp(percent / 100f, 0f, 1f), Guid.Empty) == 0; }
                    finally { Marshal.ReleaseComObject(vol); }
                }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { }
        return false;
    }

    public bool SetMute(IReadOnlyList<string>? keywords, bool mute)
    {
        try
        {
            var (dev, _, _) = FindMatchingEndpoint(keywords);
            if (dev == null) return false;
            try
            {
                var volIid = IID_IAudioEndpointVolume;
                if (dev.Activate(ref volIid, CLSCTX_ALL, IntPtr.Zero, out var volObj) == 0 && volObj is IAudioEndpointVolume vol)
                {
                    try { return vol.SetMute(mute, Guid.Empty) == 0; }
                    finally { Marshal.ReleaseComObject(vol); }
                }
            }
            finally { Marshal.ReleaseComObject(dev); }
        }
        catch { }
        return false;
    }
}
