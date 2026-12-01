using System;
using System.IO;
using System.Text.Json;

namespace DisplaySwitcher;

internal sealed class AppConfig
{
    public int MonitorIndex { get; set; } = 0;
    public uint DpInputCode { get; set; } = 15;   // 0x0F - DisplayPort
    public uint HdmiInputCode { get; set; } = 17; // 0x11 - HDMI-1
    public bool SyncDisplayModeWithInput { get; set; } = true;
    public string HdmiDisplayMode { get; set; } = "Duplicate";
    public string DpDisplayMode { get; set; } = "Extend";
    public int ModeSwitchDelayMs { get; set; } = 300;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string LocalConfigFilePath => Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
    public static string ConfigFilePath => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static AppConfig Load()
    {
        if (File.Exists(LocalConfigFilePath))
        {
            return ReadFromFile(LocalConfigFilePath);
        }

        string path = ConfigFilePath;
        if (!File.Exists(path))
        {
            var defaultConfig = new AppConfig();
            try
            {
                File.WriteAllText(path, JsonSerializer.Serialize(defaultConfig, JsonOptions));
            }
            catch
            {
                // Yazma izni yoksa varsayılan değerlerle devam et
            }
            return defaultConfig;
        }

        return ReadFromFile(path);
    }

    private static AppConfig ReadFromFile(string path)
    {
        try
        {
            string json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<AppConfig>(json, JsonOptions) ?? new AppConfig();
        }
        catch
        {
            return new AppConfig();
        }
    }
}
