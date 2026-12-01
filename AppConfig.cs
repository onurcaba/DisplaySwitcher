using System;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DisplaySwitcher;

/// <summary>
/// Config'te hem 0/1 hem true/false hem de "0"/"1" yazılabilmesini sağlar.
/// </summary>
internal sealed class IntOrBoolConverter : JsonConverter<int>
{
    public override int Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        return reader.TokenType switch
        {
            JsonTokenType.Number => reader.TryGetInt32(out int val) ? (val != 0 ? 1 : 0) : 0,
            JsonTokenType.True => 1,
            JsonTokenType.False => 0,
            JsonTokenType.String => ParseString(reader.GetString()),
            _ => 0
        };
    }

    public override void Write(Utf8JsonWriter writer, int value, JsonSerializerOptions options)
    {
        writer.WriteNumberValue(value != 0 ? 1 : 0);
    }

    private static int ParseString(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return 0;

        string trimmed = text.Trim();
        if (trimmed == "1" || trimmed.Equals("true", StringComparison.OrdinalIgnoreCase))
            return 1;

        return 0;
    }
}

internal sealed class AppConfig
{
    public int MonitorIndex { get; set; } = 0;
    public uint DpInputCode { get; set; } = 15;   // 0x0F - DisplayPort
    public uint HdmiInputCode { get; set; } = 17; // 0x11 - HDMI-1
    public bool SyncDisplayModeWithInput { get; set; } = true;
    public string HdmiDisplayMode { get; set; } = "Duplicate";
    public string DpDisplayMode { get; set; } = "Extend";
    public int ModeSwitchDelayMs { get; set; } = 400;

    /// <summary>
    /// 1 (true): Sistem tepsisinde çalışır ve Bluetooth klavye bağlantısını dinler.
    /// 0 (false): Tek seferlik geçiş yapıp kapanır (klasik mod).
    /// </summary>
    [JsonConverter(typeof(IntOrBoolConverter))]
    public int BluetoothMode { get; set; } = 1;

    /// <summary>
    /// Boş bırakılırsa tüm eşleşmiş Bluetooth klavyeleri otomatik izler.
    /// Belirli bir cihazı izlemek için cihaz adını (veya bir kısmını, örn: "MX Keys") yazabilirsiniz.
    /// </summary>
    public string BluetoothDeviceName { get; set; } = "";

    public int BluetoothPollIntervalMs { get; set; } = 1500;
    public int BluetoothDisconnectDelayMs { get; set; } = 1500;

    [JsonIgnore]
    public bool IsBluetoothModeEnabled => BluetoothMode != 0;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    public static string LocalConfigFilePath => Path.Combine(AppContext.BaseDirectory, "appsettings.Local.json");
    public static string ConfigFilePath => Path.Combine(AppContext.BaseDirectory, "appsettings.json");

    public static string ActiveConfigFilePath => File.Exists(LocalConfigFilePath) ? LocalConfigFilePath : ConfigFilePath;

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
            defaultConfig.Save();
            return defaultConfig;
        }

        return ReadFromFile(path);
    }

    public void ReloadFromDisk()
    {
        AppConfig latest = Load();
        MonitorIndex = latest.MonitorIndex;
        DpInputCode = latest.DpInputCode;
        HdmiInputCode = latest.HdmiInputCode;
        SyncDisplayModeWithInput = latest.SyncDisplayModeWithInput;
        HdmiDisplayMode = latest.HdmiDisplayMode;
        DpDisplayMode = latest.DpDisplayMode;
        ModeSwitchDelayMs = latest.ModeSwitchDelayMs;
        BluetoothMode = latest.BluetoothMode;
        BluetoothDeviceName = latest.BluetoothDeviceName;
        BluetoothPollIntervalMs = latest.BluetoothPollIntervalMs;
        BluetoothDisconnectDelayMs = latest.BluetoothDisconnectDelayMs;
    }

    public void Save()
    {
        try
        {
            string targetPath = ActiveConfigFilePath;
            File.WriteAllText(targetPath, JsonSerializer.Serialize(this, JsonOptions));
        }
        catch
        {
            // Yazma izni yoksa sessizce geç
        }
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
