using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace DisplaySwitcher;

internal enum InputSourceType
{
    Unknown,
    DisplayPort,
    Hdmi
}

internal sealed record MonitorInfoSummary(
    int Index,
    string Description,
    InputSourceType CurrentSource,
    uint RawVcpInput);

internal static class SwitchMonitor
{
    private const byte VcpInputSelect = 0x60;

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
    private struct PHYSICAL_MONITOR
    {
        public IntPtr hPhysicalMonitor;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szPhysicalMonitorDescription;
    }

    [DllImport("user32.dll")]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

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
    /// Hem Extend hem Duplicate modda GPU'nun döndürdüğü tüm fiziksel monitörleri sırasıyla toplar.
    /// </summary>
    private static List<PHYSICAL_MONITOR> GetAllPhysicalMonitors()
    {
        var hMonitors = new List<IntPtr>();
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr hMonitor, IntPtr hdc, ref RECT rect, IntPtr data) =>
        {
            hMonitors.Add(hMonitor);
            return true;
        }, IntPtr.Zero);

        var list = new List<PHYSICAL_MONITOR>();
        foreach (IntPtr hMonitor in hMonitors)
        {
            if (GetNumberOfPhysicalMonitorsFromHMONITOR(hMonitor, out uint count) && count > 0)
            {
                var arr = new PHYSICAL_MONITOR[count];
                if (GetPhysicalMonitorsFromHMONITOR(hMonitor, count, arr))
                {
                    list.AddRange(arr);
                }
            }
        }

        return list;
    }

    private static void ReleaseMonitors(List<PHYSICAL_MONITOR> monitors)
    {
        if (monitors.Count > 0)
        {
            DestroyPhysicalMonitors((uint)monitors.Count, monitors.ToArray());
        }
    }

    public static List<MonitorInfoSummary> GetMonitorSummaries(AppConfig config)
    {
        var result = new List<MonitorInfoSummary>();
        var monitors = GetAllPhysicalMonitors();
        try
        {
            for (int i = 0; i < monitors.Count; i++)
            {
                uint raw = 0;
                InputSourceType src = InputSourceType.Unknown;
                if (GetVCPFeatureAndVCPFeatureReply(monitors[i].hPhysicalMonitor, VcpInputSelect, out _, out uint curVal, out _))
                {
                    raw = curVal & 0xFF;
                    src = ClassifyInput(raw, config);
                }

                string desc = string.IsNullOrWhiteSpace(monitors[i].szPhysicalMonitorDescription)
                    ? $"Monitör {i}"
                    : monitors[i].szPhysicalMonitorDescription.Trim();

                result.Add(new MonitorInfoSummary(i, desc, src, raw));
            }
        }
        finally
        {
            ReleaseMonitors(monitors);
        }

        return result;
    }

    public static InputSourceType ToggleInput(AppConfig config)
    {
        var monitors = GetAllPhysicalMonitors();
        try
        {
            int index = config.MonitorIndex;
            if (index < 0 || index >= monitors.Count)
                return InputSourceType.Unknown;

            IntPtr handle = monitors[index].hPhysicalMonitor;
            uint currentInput = ReadCurrentOrLastInput(handle, index, config);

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

            if (config.ModeSwitchDelayMs > 0)
                Thread.Sleep(config.ModeSwitchDelayMs);

            if (TryReadHardwareInput(handle, config, out uint verifiedInput))
            {
                SaveLastInputState(index, verifiedInput);
                return ClassifyInput(verifiedInput, config);
            }

            SaveLastInputState(index, nextInput);
            return intendedSource;
        }
        finally
        {
            ReleaseMonitors(monitors);
        }
    }

    public static bool SetInputSource(int monitorIndex, InputSourceType targetSource, AppConfig config, bool forceWrite = false)
    {
        if (targetSource == InputSourceType.Unknown)
            return false;

        uint targetCode = targetSource == InputSourceType.Hdmi
            ? config.HdmiInputCode
            : config.DpInputCode;

        var monitors = GetAllPhysicalMonitors();
        try
        {
            if (monitorIndex < 0 || monitorIndex >= monitors.Count)
                return false;

            IntPtr handle = monitors[monitorIndex].hPhysicalMonitor;

            if (!forceWrite && TryReadHardwareInput(handle, config, out uint currentHw) && currentHw == targetCode)
            {
                SaveLastInputState(monitorIndex, targetCode);
                return true;
            }

            bool ok = SetVCPFeature(handle, VcpInputSelect, targetCode);
            if (ok)
            {
                SaveLastInputState(monitorIndex, targetCode);
            }
            return ok;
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

    private static uint ReadCurrentOrLastInput(IntPtr hPhysicalMonitor, int monitorIndex, AppConfig config)
    {
        if (TryReadHardwareInput(hPhysicalMonitor, config, out uint hwInput))
            return hwInput;

        string stateFile = GetStateFilePath(monitorIndex);
        if (File.Exists(stateFile) && uint.TryParse(File.ReadAllText(stateFile).Trim(), out uint savedVal))
            return savedVal;

        return config.DpInputCode;
    }

    private static void SaveLastInputState(int monitorIndex, uint inputCode)
    {
        try
        {
            File.WriteAllText(GetStateFilePath(monitorIndex), inputCode.ToString());
        }
        catch
        {
            // Temp yazma hatası kritik değil
        }
    }

    private static string GetStateFilePath(int monitorIndex)
        => Path.Combine(Path.GetTempPath(), $"ekran_gecis_input_{monitorIndex}.txt");
}
