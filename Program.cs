using System;
using System.Threading;
using System.Windows.Forms;

namespace DisplaySwitcher;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        var config = AppConfig.Load();

        // Komut satırından monitör indeksi verildiyse (örn: DisplaySwitcher.exe 0) config değerini ez
        if (args.Length > 0 && int.TryParse(args[0], out int cliMonitorIndex))
        {
            config.MonitorIndex = cliMonitorIndex;
        }

        // BluetoothMode == 1 (true) ise Sistem Tepsisinde sürekli dinleme modunda çalış
        if (config.IsBluetoothModeEnabled)
        {
            using var singleInstanceMutex = new Mutex(true, @"Local\DisplaySwitcher_BluetoothTray_Mutex", out bool createdNew);
            if (!createdNew)
            {
                return;
            }

            Application.SetHighDpiMode(HighDpiMode.SystemAware);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using var context = new TrayApplicationContext(config);
            Application.Run(context);
            return;
        }

        // BluetoothMode == 0 (false) ise eski sistemle tek seferlik geçiş yap ve kapan
        RunOneShotToggle(config);
    }

    private static void RunOneShotToggle(AppConfig config)
    {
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
    }
}
