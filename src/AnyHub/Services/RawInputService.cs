using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AnyHub.Services;

public sealed class RawInputService
{
    public const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEMOUSE = 0;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RIDEV_REMOVE = 0x00000001;

    private const ushort RI_KEY_BREAK = 0x0001;
    private const ushort RI_KEY_E0 = 0x0002;
    private const ushort RI_KEY_E1 = 0x0004;

    private const ushort RI_MOUSE_LEFT_BUTTON_DOWN = 0x0001;
    private const ushort RI_MOUSE_LEFT_BUTTON_UP = 0x0002;
    private const ushort RI_MOUSE_RIGHT_BUTTON_DOWN = 0x0004;
    private const ushort RI_MOUSE_RIGHT_BUTTON_UP = 0x0008;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_DOWN = 0x0010;
    private const ushort RI_MOUSE_MIDDLE_BUTTON_UP = 0x0020;
    private const ushort RI_MOUSE_BUTTON_4_DOWN = 0x0040;
    private const ushort RI_MOUSE_BUTTON_4_UP = 0x0080;
    private const ushort RI_MOUSE_BUTTON_5_DOWN = 0x0100;
    private const ushort RI_MOUSE_BUTTON_5_UP = 0x0200;
    private const ushort RI_MOUSE_WHEEL = 0x0400;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }
    [StructLayout(LayoutKind.Explicit)]
    private struct RAWMOUSE
    {
        [FieldOffset(0)] public ushort usFlags;
        [FieldOffset(4)] public uint ulButtons;
        [FieldOffset(4)] public ushort usButtonFlags;
        [FieldOffset(6)] public short usButtonData;
        [FieldOffset(8)] public uint ulRawButtons;
        [FieldOffset(12)] public int lLastX;
        [FieldOffset(16)] public int lLastY;
        [FieldOffset(20)] public uint ulExtraInformation;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWKEYBOARD { public ushort MakeCode; public ushort Flags; public ushort Reserved; public ushort VKey; public uint Message; public uint ExtraInformation; }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] pRawInputDevices, uint uiNumDevices, uint cbSize);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint uiCommand, IntPtr pData, ref uint pcbSize, uint cbSizeHeader);

    private readonly Queue<long> _moveTimestamps = new();
    private long _lastHzPushTick;
    private int _peakHz;
    private string _activeMode = "none";

    public event Action<string, bool>? KeyEvent;
    public event Action<string, bool>? MouseButtonEvent;
    public event Action<int, int>? MousePollingRateUpdated;

    public void Register(IntPtr hwnd)
    {
        var devices = new[]
        {
            new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd },
            new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_INPUTSINK, hwndTarget = hwnd }
        };
        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    public void Unregister()
    {
        var devices = new[]
        {
            new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x02, dwFlags = RIDEV_REMOVE, hwndTarget = IntPtr.Zero },
            new RAWINPUTDEVICE { usUsagePage = 0x01, usUsage = 0x06, dwFlags = RIDEV_REMOVE, hwndTarget = IntPtr.Zero }
        };
        RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RAWINPUTDEVICE>());
    }

    public void SetActiveMode(string mode)
    {
        _activeMode = mode;
        if (mode != "mouse") _moveTimestamps.Clear();
    }

    public void ResetMousePeak()
    {
        _peakHz = 0;
        _moveTimestamps.Clear();
        MousePollingRateUpdated?.Invoke(0, 0);
    }

    public void ProcessWmInput(IntPtr lParam)
    {
        if (_activeMode == "none") return;

        uint size = 0;
        uint headerSize = (uint)Marshal.SizeOf<RAWINPUTHEADER>();
        GetRawInputData(lParam, RID_INPUT, IntPtr.Zero, ref size, headerSize);
        if (size == 0 || size > 4096) return;

        IntPtr buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(lParam, RID_INPUT, buf, ref size, headerSize) != size) return;
            var header = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            IntPtr dataPtr = IntPtr.Add(buf, (int)headerSize);

            if (header.dwType == RIM_TYPEMOUSE && _activeMode == "mouse")
                HandleMouse(Marshal.PtrToStructure<RAWMOUSE>(dataPtr));
            else if (header.dwType == RIM_TYPEKEYBOARD && _activeMode == "keyboard")
                HandleKeyboard(Marshal.PtrToStructure<RAWKEYBOARD>(dataPtr));
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    private void HandleMouse(RAWMOUSE m)
    {
        ushort f = m.usButtonFlags;
        if ((f & RI_MOUSE_LEFT_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke("LMB", true);
        if ((f & RI_MOUSE_LEFT_BUTTON_UP) != 0) MouseButtonEvent?.Invoke("LMB", false);
        if ((f & RI_MOUSE_RIGHT_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke("RMB", true);
        if ((f & RI_MOUSE_RIGHT_BUTTON_UP) != 0) MouseButtonEvent?.Invoke("RMB", false);
        if ((f & RI_MOUSE_MIDDLE_BUTTON_DOWN) != 0) MouseButtonEvent?.Invoke("MMB", true);
        if ((f & RI_MOUSE_MIDDLE_BUTTON_UP) != 0) MouseButtonEvent?.Invoke("MMB", false);
        if ((f & RI_MOUSE_BUTTON_4_DOWN) != 0) MouseButtonEvent?.Invoke("X1", true);
        if ((f & RI_MOUSE_BUTTON_4_UP) != 0) MouseButtonEvent?.Invoke("X1", false);
        if ((f & RI_MOUSE_BUTTON_5_DOWN) != 0) MouseButtonEvent?.Invoke("X2", true);
        if ((f & RI_MOUSE_BUTTON_5_UP) != 0) MouseButtonEvent?.Invoke("X2", false);
        if ((f & RI_MOUSE_WHEEL) != 0)
            MouseButtonEvent?.Invoke(m.usButtonData > 0 ? "WHEEL_UP" : "WHEEL_DOWN", true);

        if (m.lLastX != 0 || m.lLastY != 0)
        {
            long now = Stopwatch.GetTimestamp();
            long windowTicks = Stopwatch.Frequency / 4;
            _moveTimestamps.Enqueue(now);
            while (_moveTimestamps.Count > 0 && (now - _moveTimestamps.Peek()) > windowTicks)
                _moveTimestamps.Dequeue();

            long pushInterval = Stopwatch.Frequency / 20;
            if (now - _lastHzPushTick >= pushInterval)
            {
                _lastHzPushTick = now;
                int hz = 0;
                if (_moveTimestamps.Count >= 2)
                {
                    double elapsedSec = (double)(now - _moveTimestamps.Peek()) / Stopwatch.Frequency;
                    if (elapsedSec > 0.01) hz = (int)Math.Round((_moveTimestamps.Count - 1) / elapsedSec);
                }
                if (hz > _peakHz && hz <= 8500) _peakHz = hz;
                MousePollingRateUpdated?.Invoke(hz, _peakHz);
            }
        }
    }

    private void HandleKeyboard(RAWKEYBOARD k)
    {
        if (k.VKey == 0xFF) return;
        bool isDown = (k.Flags & RI_KEY_BREAK) == 0;
        bool isE0 = (k.Flags & RI_KEY_E0) != 0;
        bool isE1 = (k.Flags & RI_KEY_E1) != 0;

        string? code = MapScanCodeToDomCode(k.MakeCode, isE0, isE1, k.VKey);
        if (!string.IsNullOrEmpty(code)) KeyEvent?.Invoke(code, isDown);
    }

    private static string? MapScanCodeToDomCode(ushort sc, bool e0, bool e1, ushort vkey)
    {
        if (e1 && sc == 0x1D) return "Pause";
        if (e0)
        {
            return sc switch
            {
                0x1C => "NumpadEnter", 0x1D => "ControlRight", 0x35 => "NumpadDivide",
                0x37 => "PrintScreen", 0x38 => "AltRight", 0x47 => "Home",
                0x48 => "ArrowUp", 0x49 => "PageUp", 0x4B => "ArrowLeft",
                0x4D => "ArrowRight", 0x4F => "End", 0x50 => "ArrowDown",
                0x51 => "PageDown", 0x52 => "Insert", 0x53 => "Delete",
                0x5B => "MetaLeft", 0x5C => "MetaRight", 0x5D => "ContextMenu",
                _ => null
            };
        }
        return sc switch
        {
            0x01 => "Escape",
            0x02 => "Digit1", 0x03 => "Digit2", 0x04 => "Digit3", 0x05 => "Digit4", 0x06 => "Digit5",
            0x07 => "Digit6", 0x08 => "Digit7", 0x09 => "Digit8", 0x0A => "Digit9", 0x0B => "Digit0",
            0x0C => "Minus", 0x0D => "Equal", 0x0E => "Backspace", 0x0F => "Tab",
            0x10 => "KeyQ", 0x11 => "KeyW", 0x12 => "KeyE", 0x13 => "KeyR", 0x14 => "KeyT",
            0x15 => "KeyY", 0x16 => "KeyU", 0x17 => "KeyI", 0x18 => "KeyO", 0x19 => "KeyP",
            0x1A => "BracketLeft", 0x1B => "BracketRight", 0x1C => "Enter", 0x1D => "ControlLeft",
            0x1E => "KeyA", 0x1F => "KeyS", 0x20 => "KeyD", 0x21 => "KeyF", 0x22 => "KeyG",
            0x23 => "KeyH", 0x24 => "KeyJ", 0x25 => "KeyK", 0x26 => "KeyL",
            0x27 => "Semicolon", 0x28 => "Quote", 0x29 => "Backquote", 0x2A => "ShiftLeft", 0x2B => "Backslash",
            0x2C => "KeyZ", 0x2D => "KeyX", 0x2E => "KeyC", 0x2F => "KeyV", 0x30 => "KeyB",
            0x31 => "KeyN", 0x32 => "KeyM", 0x33 => "Comma", 0x34 => "Period", 0x35 => "Slash",
            0x36 => "ShiftRight", 0x37 => "NumpadMultiply", 0x38 => "AltLeft", 0x39 => "Space",
            0x3A => "CapsLock",
            0x3B => "F1", 0x3C => "F2", 0x3D => "F3", 0x3E => "F4", 0x3F => "F5", 0x40 => "F6",
            0x41 => "F7", 0x42 => "F8", 0x43 => "F9", 0x44 => "F10",
            0x45 => "NumLock", 0x46 => "ScrollLock",
            0x47 => "Numpad7", 0x48 => "Numpad8", 0x49 => "Numpad9", 0x4A => "NumpadSubtract",
            0x4B => "Numpad4", 0x4C => "Numpad5", 0x4D => "Numpad6", 0x4E => "NumpadAdd",
            0x4F => "Numpad1", 0x50 => "Numpad2", 0x51 => "Numpad3",
            0x52 => "Numpad0", 0x53 => "NumpadDecimal",
            0x57 => "F11", 0x58 => "F12",
            _ => vkey == 0x5B ? "MetaLeft" : null
        };
    }
}
