using DisplaySwitcher;

var config = AppConfig.Load();

// Komut satırından monitör indeksi verildiyse (örn: DisplaySwitcher.exe 0) config değerini ez
if (args.Length > 0 && int.TryParse(args[0], out int cliMonitorIndex))
{
    config.MonitorIndex = cliMonitorIndex;
}

InputSourceType activeSource = SwitchMonitor.ToggleInput(config);

if (config.SyncDisplayModeWithInput)
{
    if (activeSource == InputSourceType.Hdmi)
    {
        SwitchMode.SetMode(config.HdmiDisplayMode);
    }
    else if (activeSource == InputSourceType.DisplayPort)
    {
        SwitchMode.SetMode(config.DpDisplayMode);
    }
}
else
{
    SwitchMode.Toggle();
}
