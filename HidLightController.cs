using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TRL1v2Guard;

/// <summary>
/// 雷神 L1 v2 (TRL1V2 / WCH CH9326) 原生 Windows HID 通信控制器。
/// 协议来源：https://www.thunderobot.com/light/#/L1v2
/// 33字节 Output Report: [0x00, 0x07, 0xFF, 0x5A, 0xA5, cmd, flag(1|2交替), 0xFF, checksum, 0x00*24]
/// </summary>
public sealed class HidLightController
{
    public const ushort TargetVid = 0x1A86;
    public const ushort TargetPid = 0xE010;
    public const byte CmdPowerToggle = 250;
    public const int ColorTempOffset = 108;

    // 实测固件电源切换存在淡入/淡出冷却期；亮度和色温支持高频无级调节
    private const int PowerToggleCooldownMs = 1500;
    private const int GeneralCommandCooldownMs = 30;

    private readonly object _sync = new();
    private byte _updateFlag;
    private string? _cachedDevicePath;
    private DateTime _lastPowerCmdUtc = DateTime.MinValue;
    private DateTime _lastAnyCmdUtc = DateTime.MinValue;

    public HidLightController(byte initialFlag)
    {
        _updateFlag = (initialFlag == 1 || initialFlag == 2) ? initialFlag : (byte)2;
    }

    public byte CurrentFlag
    {
        get { lock (_sync) return _updateFlag; }
    }

    public string? FindDevicePath()
    {
        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, null, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize == 0) continue;

                IntPtr detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    string? path = Marshal.PtrToStringAuto(IntPtr.Add(detailBuffer, 4));
                    if (string.IsNullOrEmpty(path)) continue;

                    using var handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
                    if (handle.IsInvalid) continue;

                    var attr = new HIDD_ATTRIBUTES { Size = (uint)Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (HidD_GetAttributes(handle, ref attr) && attr.VendorID == TargetVid && attr.ProductID == TargetPid)
                    {
                        return path;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        return null;
    }

    public static Guid GetHidInterfaceGuid()
    {
        HidD_GetHidGuid(out Guid hidGuid);
        return hidGuid;
    }

    public void InvalidateCachedPath()
    {
        lock (_sync) _cachedDevicePath = null;
    }

    public bool IsConnected()
    {
        string? path = FindDevicePath();
        lock (_sync) _cachedDevicePath = path;
        return path != null;
    }

    public bool SendPowerToggle(out string? error) => SendRawCommand(CmdPowerToggle, isPowerToggle: true, out error);

    public bool SetBrightness(int percent, out string? error)
    {
        byte cmd = (byte)Math.Clamp(percent, 0, 100);
        return SendRawCommand(cmd, isPowerToggle: false, out error);
    }

    public bool SetColorTemp(int percent, out string? error)
    {
        byte cmd = (byte)(Math.Clamp(percent, 0, 100) + ColorTempOffset);
        return SendRawCommand(cmd, isPowerToggle: false, out error);
    }

    private bool SendRawCommand(byte cmd, bool isPowerToggle, out string? error)
    {
        lock (_sync)
        {
            string? path = _cachedDevicePath ?? FindDevicePath();
            if (path == null)
            {
                error = "未检测到雷神 L1 v2 挂灯 (VID 1A86 / PID E010)";
                return false;
            }

            // 遵守固件冷却间隔，避免连续指令被单片机丢弃
            var now = DateTime.UtcNow;
            int waitMs = 0;
            if (isPowerToggle)
            {
                int sincePower = (int)(now - _lastPowerCmdUtc).TotalMilliseconds;
                if (sincePower < PowerToggleCooldownMs) waitMs = Math.Max(waitMs, PowerToggleCooldownMs - sincePower);
            }
            int sinceAny = (int)(now - _lastAnyCmdUtc).TotalMilliseconds;
            if (sinceAny < GeneralCommandCooldownMs) waitMs = Math.Max(waitMs, GeneralCommandCooldownMs - sinceAny);
            if (waitMs > 0) Thread.Sleep(waitMs);

            byte nextFlag = _updateFlag == 1 ? (byte)2 : (byte)1;
            byte[] report = BuildReport(cmd, nextFlag);

            // 优先使用缓存路径实现毫秒级无级响应；失败时刷新路径重试一次（应对 USB 重插）
            if (!TryWriteReport(path, report, out int win32Err))
            {
                _cachedDevicePath = null;
                path = FindDevicePath();
                if (path == null)
                {
                    error = "未检测到雷神 L1 v2 挂灯 (VID 1A86 / PID E010)";
                    return false;
                }
                if (!TryWriteReport(path, report, out win32Err))
                {
                    error = $"写入 HID 报文失败 (Win32错误 {win32Err})";
                    return false;
                }
            }

            _cachedDevicePath = path;
            _updateFlag = nextFlag;
            var sentAt = DateTime.UtcNow;
            _lastAnyCmdUtc = sentAt;
            if (isPowerToggle) _lastPowerCmdUtc = sentAt;

            error = null;
            return true;
        }
    }

    private static bool TryWriteReport(string path, byte[] report, out int win32Error)
    {
        using var handle = CreateFile(path, GENERIC_READ | GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        if (!WriteFile(handle, report, (uint)report.Length, out uint written, IntPtr.Zero) || written != report.Length)
        {
            win32Error = Marshal.GetLastWin32Error();
            return false;
        }

        win32Error = 0;
        return true;
    }

    internal static byte[] BuildReport(byte cmd, byte flag)
    {
        byte[] rep = new byte[33];
        rep[0] = 0x00; // Report ID 0
        rep[1] = 0x07; // CH9326 有效串口负载长度 = 7
        rep[2] = 0xFF;
        rep[3] = 0x5A;
        rep[4] = 0xA5;
        rep[5] = cmd;
        rep[6] = flag;
        rep[7] = 0xFF;
        rep[8] = (byte)((510 + cmd + flag + 255) % 256);
        return rep;
    }

    #region Win32 P/Invoke

    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public uint Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [DllImport("hid.dll")]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData, uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    #endregion
}

