using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace DisplaySwitcher;

internal enum InputSourceType
{
    Unknown,
    DisplayPort,
    Hdmi
}

internal static class SwitchMonitor
{
    private const byte VcpInputSelect = 0x60;
    private const uint EDD_GET_DEVICE_INTERFACE_NAME = 0x00000001;
    private const uint DISPLAY_DEVICE_ATTACHED_TO_DESKTOP = 0x00000001;

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceString;

        public uint StateFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceID;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string DeviceKey;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    private sealed record MonitorEntry(PHYSICAL_MONITOR Physical, string HardwareId, int DiscoveryOrder);

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? lpDevice, uint iDevNum, ref DISPLAY_DEVICE lpDisplayDevice, uint dwFlags);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMonitor, out uint pdwNumberOfPhysicalMonitors);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetPhysicalMonitorsFromHMONITOR(
        IntPtr hMonitor,
        uint dwPhysicalMonitorArraySize,
        [Out] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool GetVCPFeatureAndVCPFeatureReply(
        IntPtr hMonitor,
        byte bVCPCode,
        out int pvct,
        out uint pdwCurrentValue,
        out uint pdwMaximumValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool SetVCPFeature(IntPtr hMonitor, byte bVCPCode, uint dwNewValue);

    [DllImport("dxva2.dll", SetLastError = true)]
    private static extern bool DestroyPhysicalMonitors(uint dwPhysicalMonitorArraySize, [In] PHYSICAL_MONITOR[] pPhysicalMonitorArray);

    /// <summary>
    /// Extend ve Duplicate modları arasında geçiş yapıldığında Windows DISPLAY1/DISPLAY2 sırasını değiştirebildiği için
    /// tüm fiziksel monitörleri Hardware ID (ör. UID4353, UID4355) sırasına göre deterministik olarak sıralar.
    /// Böylece MonitorIndex=0 ve MonitorIndex=1 her modda her zaman aynı fiziksel monitörü temsil eder.
    /// </summary>
    private static List<MonitorEntry> GetOrderedMonitors()
    {
        var hMonitors = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
        {
            hMonitors.Add(hMonitor);
            return true;
        }, IntPtr.Zero);

        var entries = new List<MonitorEntry>();
        int order = 0;

        foreach (IntPtr hMonitor in hMonitors)
        {
            var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
            string gdiDevice = GetMonitorInfo(hMonitor, ref mi) ? mi.szDevice : string.Empty;
            List<string> hardwareIds = GetAttachedMonitorHardwareIds(gdiDevice);

            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
            {
                var arr = new PHYSICAL_MONITOR[count];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, arr))
                {
                    for (int i = 0; i < count; i++)
                    {
                        string hwId = i < hardwareIds.Count ? hardwareIds[i] : string.Empty;
                        entries.Add(new MonitorEntry(arr[i], hwId, order++));
                    }
                }
            }
        }

        return entries
            .OrderBy(e => string.IsNullOrEmpty(e.HardwareId) ? 1 : 0)
            .ThenBy(e => e.HardwareId, StringComparer.OrdinalIgnoreCase)
            .ThenBy(e => e.DiscoveryOrder)
            .ToList();
    }

    private static List<string> GetAttachedMonitorHardwareIds(string gdiDeviceName)
    {
        var ids = new List<string>();
        if (string.IsNullOrEmpty(gdiDeviceName))
            return ids;

        for (uint i = 0; ; i++)
        {
            var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
            if (!EnumDisplayDevices(gdiDeviceName, i, ref dd, EDD_GET_DEVICE_INTERFACE_NAME))
                break;

            if ((dd.StateFlags & DISPLAY_DEVICE_ATTACHED_TO_DESKTOP) != 0)
            {
                ids.Add(dd.DeviceID ?? string.Empty);
            }
        }

        return ids;
    }

    private static void ReleaseMonitors(List<MonitorEntry> entries)
    {
        if (entries.Count > 0)
        {
            PHYSICAL_MONITOR[] raw = entries.Select(e => e.Physical).ToArray();
            DestroyPhysicalMonitors((uint)raw.Length, raw);
        }
    }

    public static InputSourceType ToggleInput(AppConfig config)
    {
        var monitors = GetOrderedMonitors();
        try
        {
            int index = config.MonitorIndex;
            if (index < 0 || index >= monitors.Count)
                return InputSourceType.Unknown;

            MonitorEntry target = monitors[index];
            IntPtr handle = target.Physical.hPhysicalMonitor;
            string stateKey = GetMonitorStateKey(target, index);

            uint currentInput = ReadCurrentOrLastInput(handle, stateKey, config);

            uint nextInput;
            InputSourceType intendedSource;

            if ((currentInput & 0xFF) == config.DpInputCode)
            {
                nextInput = config.HdmiInputCode;
                intendedSource = InputSourceType.Hdmi;
            }
            else
            {
                nextInput = config.DpInputCode;
                intendedSource = InputSourceType.DisplayPort;
            }

            if (!SetVCPFeature(handle, VcpInputSelect, nextInput))
                return ClassifyInput(currentInput, config);

            // Kısa bekleme sonrası monitörün gerçek VCP 0x60 durumunu tekrar doğrula
            if (config.ModeSwitchDelayMs > 0)
                Thread.Sleep(config.ModeSwitchDelayMs);

            if (TryReadHardwareInput(handle, config, out uint verifiedInput))
            {
                SaveLastInputState(stateKey, verifiedInput);
                return ClassifyInput(verifiedInput, config);
            }

            SaveLastInputState(stateKey, nextInput);
            return intendedSource;
        }
        finally
        {
            ReleaseMonitors(monitors);
        }
    }

    private static InputSourceType ClassifyInput(uint inputCode, AppConfig config)
    {
        uint normalized = inputCode & 0xFF;
        if (normalized == config.HdmiInputCode)
            return InputSourceType.Hdmi;
        if (normalized == config.DpInputCode)
            return InputSourceType.DisplayPort;

        return InputSourceType.Unknown;
    }

    private static bool TryReadHardwareInput(IntPtr hPhysicalMonitor, AppConfig config, out uint normalizedInput)
    {
        if (GetVCPFeatureAndVCPFeatureReply(hPhysicalMonitor, VcpInputSelect, out _, out uint currentVal, out _))
        {
            uint normalized = currentVal & 0xFF;
            if (normalized == config.DpInputCode || normalized == config.HdmiInputCode)
            {
                normalizedInput = normalized;
                return true;
            }
        }

        normalizedInput = 0;
        return false;
    }

    private static uint ReadCurrentOrLastInput(IntPtr hPhysicalMonitor, string stateKey, AppConfig config)
    {
        if (TryReadHardwareInput(hPhysicalMonitor, config, out uint hwInput))
            return hwInput;

        string stateFile = GetStateFilePath(stateKey);
        if (File.Exists(stateFile) && uint.TryParse(File.ReadAllText(stateFile).Trim(), out uint savedVal))
            return savedVal;

        return config.DpInputCode;
    }

    private static void SaveLastInputState(string stateKey, uint inputCode)
    {
        try
        {
            File.WriteAllText(GetStateFilePath(stateKey), inputCode.ToString());
        }
        catch
        {
            // Temp yazma hatası kritik değil
        }
    }

    private static string GetMonitorStateKey(MonitorEntry entry, int fallbackIndex)
    {
        if (!string.IsNullOrWhiteSpace(entry.HardwareId))
        {
            char[] safe = entry.HardwareId
                .Where(char.IsLetterOrDigit)
                .ToArray();
            if (safe.Length > 0)
                return new string(safe);
        }

        return fallbackIndex.ToString();
    }

    private static string GetStateFilePath(string stateKey)
        => Path.Combine(Path.GetTempPath(), $"ekran_gecis_input_{stateKey}.txt");
}
