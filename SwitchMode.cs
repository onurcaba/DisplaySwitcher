using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace DisplaySwitcher;

internal static class SwitchMode
{
    private const uint QDC_DATABASE_CURRENT = 0x00000004;

    private const uint DISPLAYCONFIG_TOPOLOGY_INTERNAL = 0x00000001;
    private const uint DISPLAYCONFIG_TOPOLOGY_CLONE = 0x00000002;
    private const uint DISPLAYCONFIG_TOPOLOGY_EXTEND = 0x00000004;
    private const uint DISPLAYCONFIG_TOPOLOGY_EXTERNAL = 0x00000008;

    private const uint SDC_TOPOLOGY_INTERNAL = 0x00000001;
    private const uint SDC_TOPOLOGY_CLONE = 0x00000002;
    private const uint SDC_TOPOLOGY_EXTEND = 0x00000004;
    private const uint SDC_TOPOLOGY_EXTERNAL = 0x00000008;
    private const uint SDC_APPLY = 0x00000080;

    [DllImport("user32.dll")]
    private static extern int GetDisplayConfigBufferSizes(
        uint flags,
        out uint numPathArrayElements,
        out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    private static extern int QueryDisplayConfig(
        uint flags,
        ref uint numPathArrayElements,
        IntPtr pathArray,
        ref uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        out uint currentTopologyId);

    [DllImport("user32.dll")]
    private static extern int SetDisplayConfig(
        uint numPathArrayElements,
        IntPtr pathArray,
        uint numModeInfoArrayElements,
        IntPtr modeInfoArray,
        uint flags);

    /// <summary>
    /// Config'ten gelen mod adına ("Extend", "Duplicate", "Internal", "External") göre ekran modunu kesin olarak ayarlar.
    /// </summary>
    public static void SetMode(string modeName)
    {
        if (string.IsNullOrWhiteSpace(modeName))
            return;

        string normalized = modeName.Trim().ToLowerInvariant();

        switch (normalized)
        {
            case "duplicate":
            case "clone":
                ApplyTopology(SDC_TOPOLOGY_CLONE, DISPLAYCONFIG_TOPOLOGY_CLONE, "2", isDuplicate: true);
                break;

            case "extend":
                ApplyTopology(SDC_TOPOLOGY_EXTEND, DISPLAYCONFIG_TOPOLOGY_EXTEND, "3", isDuplicate: false);
                break;

            case "internal":
            case "pc":
                ApplyTopology(SDC_TOPOLOGY_INTERNAL, DISPLAYCONFIG_TOPOLOGY_INTERNAL, "1", isDuplicate: false);
                break;

            case "external":
            case "second":
                ApplyTopology(SDC_TOPOLOGY_EXTERNAL, DISPLAYCONFIG_TOPOLOGY_EXTERNAL, "4", isDuplicate: false);
                break;
        }
    }

    public static void Toggle()
    {
        uint currentTopology = GetCurrentTopology();
        if (currentTopology == DISPLAYCONFIG_TOPOLOGY_CLONE)
        {
            ApplyTopology(SDC_TOPOLOGY_EXTEND, DISPLAYCONFIG_TOPOLOGY_EXTEND, "3", isDuplicate: false);
            return;
        }

        if (currentTopology == DISPLAYCONFIG_TOPOLOGY_EXTEND)
        {
            ApplyTopology(SDC_TOPOLOGY_CLONE, DISPLAYCONFIG_TOPOLOGY_CLONE, "2", isDuplicate: true);
            return;
        }

        string stateFile = GetStateFilePath();
        if (File.Exists(stateFile))
            ApplyTopology(SDC_TOPOLOGY_EXTEND, DISPLAYCONFIG_TOPOLOGY_EXTEND, "3", isDuplicate: false);
        else
            ApplyTopology(SDC_TOPOLOGY_CLONE, DISPLAYCONFIG_TOPOLOGY_CLONE, "2", isDuplicate: true);
    }

    private static void ApplyTopology(uint sdcTopologyFlag, uint expectedTopologyId, string displaySwitchArg, bool isDuplicate)
    {
        UpdateTempStateFile(isDuplicate);

        // Zaten istenen moddaysa ekranı boşuna karartma
        if (GetCurrentTopology() == expectedTopologyId)
            return;

        // Önce doğrudan Windows API (SetDisplayConfig) ile kesin geçiş yap, hata dönerse DisplaySwitch.exe çalıştır
        int result = SetDisplayConfig(0, IntPtr.Zero, 0, IntPtr.Zero, sdcTopologyFlag | SDC_APPLY);
        if (result != 0)
        {
            var psi = new ProcessStartInfo("DisplaySwitch.exe", displaySwitchArg)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            Process.Start(psi);
        }
    }

    private static void UpdateTempStateFile(bool isDuplicate)
    {
        string stateFile = GetStateFilePath();
        try
        {
            if (isDuplicate)
                File.WriteAllText(stateFile, "duplicate");
            else if (File.Exists(stateFile))
                File.Delete(stateFile);
        }
        catch
        {
            // Temp dosyası hatası kritik değil
        }
    }

    private static uint GetCurrentTopology()
    {
        if (GetDisplayConfigBufferSizes(QDC_DATABASE_CURRENT, out uint numPaths, out uint numModes) != 0)
            return 0;

        IntPtr paths = Marshal.AllocHGlobal((int)numPaths * 72);
        IntPtr modes = Marshal.AllocHGlobal((int)numModes * 64);
        try
        {
            if (QueryDisplayConfig(QDC_DATABASE_CURRENT, ref numPaths, paths, ref numModes, modes, out uint topologyId) == 0)
                return topologyId;

            return 0;
        }
        finally
        {
            Marshal.FreeHGlobal(paths);
            Marshal.FreeHGlobal(modes);
        }
    }

    private static string GetStateFilePath()
        => Path.Combine(Path.GetTempPath(), "ekran_modu.txt");
}
