using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DisplaySwitcher;

internal sealed class TrayApplicationContext : ApplicationContext
{
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    private readonly AppConfig _config;
    private readonly BluetoothWatcher _watcher;
    private readonly NotifyIcon _notifyIcon;
    private readonly ContextMenuStrip _contextMenu;
    private readonly ToolStripMenuItem _statusMenuItem;
    private readonly ToolStripMenuItem _monitorSelectMenu;
    private readonly ToolStripMenuItem _deviceSelectMenu;
    private readonly FileSystemWatcher? _configFileWatcher;

    private readonly Icon _connectedIcon;
    private readonly Icon _disconnectedIcon;
    private readonly SemaphoreSlim _switchLock = new(1, 1);

    private bool _disposed;

    public TrayApplicationContext(AppConfig config)
    {
        _config = config;

        _connectedIcon = CreateTrayIcon(Color.FromArgb(0, 120, 215), Color.FromArgb(16, 185, 129));
        _disconnectedIcon = CreateTrayIcon(Color.FromArgb(90, 98, 110), Color.FromArgb(245, 158, 11));

        _statusMenuItem = new ToolStripMenuItem("Bluetooth durumu kontrol ediliyor...")
        {
            Enabled = false
        };

        _monitorSelectMenu = new ToolStripMenuItem("Hedef Monitör Seçimi");
        _deviceSelectMenu = new ToolStripMenuItem("İzlenen Bluetooth Cihazı");

        var forceDpItem = new ToolStripMenuItem("Manuel: DisplayPort + Extend");
        forceDpItem.Click += (_, _) => _ = ApplyStateAsync(isConnected: true);

        var forceHdmiItem = new ToolStripMenuItem("Manuel: HDMI + Duplicate");
        forceHdmiItem.Click += (_, _) => _ = ApplyStateAsync(isConnected: false);

        var openConfigItem = new ToolStripMenuItem("Ayarları Aç (appsettings.json)");
        openConfigItem.Click += (_, _) => OpenConfigFile();

        var exitItem = new ToolStripMenuItem("Çıkış");
        exitItem.Click += (_, _) => ExitApplication();

        _contextMenu = new ContextMenuStrip();
        _contextMenu.Items.Add(_statusMenuItem);
        _contextMenu.Items.Add(_monitorSelectMenu);
        _contextMenu.Items.Add(_deviceSelectMenu);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(forceDpItem);
        _contextMenu.Items.Add(forceHdmiItem);
        _contextMenu.Items.Add(openConfigItem);
        _contextMenu.Items.Add(new ToolStripSeparator());
        _contextMenu.Items.Add(exitItem);
        _contextMenu.Opening += (_, _) =>
        {
            PopulateMonitorSelectionMenu();
            PopulateDeviceSelectionMenu();
        };

        _notifyIcon = new NotifyIcon
        {
            Icon = _disconnectedIcon,
            ContextMenuStrip = _contextMenu,
            Text = "DisplaySwitcher (Bluetooth Modu)",
            Visible = true
        };

        _configFileWatcher = CreateConfigWatcher();

        _watcher = new BluetoothWatcher(_config);
        _watcher.SnapshotUpdated += OnSnapshotUpdated;
        _watcher.ConnectionChanged += OnBluetoothConnectionChanged;
        _watcher.Start();
    }

    private FileSystemWatcher? CreateConfigWatcher()
    {
        try
        {
            string dir = AppContext.BaseDirectory;
            var fsw = new FileSystemWatcher(dir, "appsettings*.json")
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName,
                EnableRaisingEvents = true
            };

            fsw.Changed += (_, _) =>
            {
                try
                {
                    Thread.Sleep(150);
                    _config.ReloadFromDisk();
                }
                catch
                {
                }
            };

            return fsw;
        }
        catch
        {
            return null;
        }
    }

    private void OnSnapshotUpdated(BluetoothConnectionSnapshot snapshot)
    {
        if (_disposed)
            return;

        if (!snapshot.HasMatchingDevice)
        {
            _statusMenuItem.Text = $"Monitör [{_config.MonitorIndex}] | BT Klavye bulunamadı (Cihaz seçin)";
            SetTrayTooltip("DisplaySwitcher - BT Klavye Yok");
            return;
        }

        string name = string.IsNullOrWhiteSpace(snapshot.ActiveDeviceName) ? "BT Klavye" : snapshot.ActiveDeviceName;
        if (snapshot.IsConnected)
        {
            _statusMenuItem.Text = $"Monitör [{_config.MonitorIndex}] | Bağlı: {name} → DP / {_config.DpDisplayMode}";
            _notifyIcon.Icon = _connectedIcon;
            SetTrayTooltip($"DisplaySwitcher [M{_config.MonitorIndex}]: {name} Bağlı");
        }
        else
        {
            _statusMenuItem.Text = $"Monitör [{_config.MonitorIndex}] | Kopuk: {name} → HDMI / {_config.HdmiDisplayMode}";
            _notifyIcon.Icon = _disconnectedIcon;
            SetTrayTooltip($"DisplaySwitcher [M{_config.MonitorIndex}]: {name} Kopuk");
        }
    }

    private void OnBluetoothConnectionChanged(bool isConnected, string deviceName)
    {
        _ = ApplyStateAsync(isConnected);
    }

    private async Task ApplyStateAsync(bool isConnected)
    {
        if (_disposed)
            return;

        await _switchLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_disposed)
                return;

            await Task.Run(() =>
            {
                int targetMonitor = _config.MonitorIndex;
                int delay = Math.Max(250, _config.ModeSwitchDelayMs);

                if (isConnected)
                {
                    // 1. Önce masaüstünü Extend moduna al ki monitör indeks sırası her zaman Extend düzeninde sabit olsun
                    SwitchMode.SetMode(_config.DpDisplayMode);
                    Thread.Sleep(delay);

                    // 2. Seçili indeksteki monitörü DisplayPort kaynağına geçir
                    SwitchMonitor.SetInputSource(targetMonitor, InputSourceType.DisplayPort, _config, forceWrite: true);
                }
                else
                {
                    // 1. Masaüstü henüz Extend modundayken seçili indeksteki monitörü HDMI kaynağına geçir
                    SwitchMonitor.SetInputSource(targetMonitor, InputSourceType.Hdmi, _config, forceWrite: true);
                    Thread.Sleep(delay);

                    // 2. Ardından masaüstünü Duplicate moduna al
                    SwitchMode.SetMode(_config.HdmiDisplayMode);
                }
            }).ConfigureAwait(false);
        }
        catch
        {
            // Donanım geçişi sırasında geçici hata olursa dinleme döngüsü kırılmasın
        }
        finally
        {
            if (!_disposed)
            {
                try
                {
                    _switchLock.Release();
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private void PopulateMonitorSelectionMenu()
    {
        _monitorSelectMenu.DropDownItems.Clear();

        List<MonitorInfoSummary> monitors = SwitchMonitor.GetMonitorSummaries(_config);
        int maxCount = Math.Max(2, monitors.Count);

        for (int i = 0; i < maxCount; i++)
        {
            string sourceInfo = string.Empty;
            if (i < monitors.Count)
            {
                string srcLabel = monitors[i].CurrentSource switch
                {
                    InputSourceType.DisplayPort => "DP",
                    InputSourceType.Hdmi => "HDMI",
                    _ => $"VCP:{monitors[i].RawVcpInput}"
                };
                sourceInfo = $" (Şu an: {srcLabel})";
            }

            int capturedIndex = i;
            var item = new ToolStripMenuItem($"Index {i}{sourceInfo}")
            {
                Checked = _config.MonitorIndex == i
            };
            item.Click += (_, _) => SelectMonitorIndex(capturedIndex);
            _monitorSelectMenu.DropDownItems.Add(item);
        }
    }

    private void SelectMonitorIndex(int newIndex)
    {
        _config.MonitorIndex = newIndex;
        _config.Save();
        _watcher.ForceReevaluate();
    }

    private void PopulateDeviceSelectionMenu()
    {
        _deviceSelectMenu.DropDownItems.Clear();

        string currentFilter = (_config.BluetoothDeviceName ?? string.Empty).Trim();

        var autoItem = new ToolStripMenuItem("Otomatik (Tüm Bluetooth Klavyeler)")
        {
            Checked = string.IsNullOrEmpty(currentFilter)
        };
        autoItem.Click += (_, _) => SelectBluetoothDevice(string.Empty);
        _deviceSelectMenu.DropDownItems.Add(autoItem);

        BluetoothConnectionSnapshot snapshot = _watcher.QuerySnapshot();
        if (snapshot.PairedDevices.Count > 0)
        {
            _deviceSelectMenu.DropDownItems.Add(new ToolStripSeparator());

            foreach (BluetoothDeviceStatus dev in snapshot.PairedDevices)
            {
                string tag = dev.IsKeyboard ? " [Klavye]" : string.Empty;
                string state = dev.IsConnected ? "Bağlı" : "Kopuk";
                var item = new ToolStripMenuItem($"{dev.Name}{tag} ({state})")
                {
                    Checked = !string.IsNullOrEmpty(currentFilter) &&
                              dev.Name.Equals(currentFilter, StringComparison.OrdinalIgnoreCase)
                };

                string selectedName = dev.Name;
                item.Click += (_, _) => SelectBluetoothDevice(selectedName);
                _deviceSelectMenu.DropDownItems.Add(item);
            }
        }
    }

    private void SelectBluetoothDevice(string deviceName)
    {
        _config.BluetoothDeviceName = deviceName;
        _config.Save();
        _watcher.ForceReevaluate();
    }

    private static void OpenConfigFile()
    {
        try
        {
            string path = AppConfig.ActiveConfigFilePath;
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{path}\"")
            {
                UseShellExecute = true
            });
        }
        catch
        {
            // Editör açılamazsa sessizce geç
        }
    }

    private void SetTrayTooltip(string text)
    {
        if (text.Length > 60)
            text = text[..57] + "...";

        _notifyIcon.Text = text;
    }

    private void ExitApplication()
    {
        DisposeResources();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DisposeResources();
        }
        base.Dispose(disposing);
    }

    private void DisposeResources()
    {
        if (_disposed)
            return;

        _disposed = true;
        _configFileWatcher?.Dispose();
        _watcher.Dispose();
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _contextMenu.Dispose();
        _connectedIcon.Dispose();
        _disconnectedIcon.Dispose();
        _switchLock.Dispose();
    }

    private static Icon CreateTrayIcon(Color screenColor, Color badgeColor)
    {
        using var bmp = new Bitmap(32, 32);
        using (Graphics g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var screenBrush = new SolidBrush(screenColor);
            using var framePen = new Pen(Color.White, 2f);
            g.FillRoundedRectangle(screenBrush, 3, 5, 24, 17, 4);
            g.DrawRoundedRectangle(framePen, 3, 5, 24, 17, 4);

            using var standPen = new Pen(Color.White, 2.2f);
            g.DrawLine(standPen, 15, 22, 15, 27);
            g.DrawLine(standPen, 10, 27, 20, 27);

            using var badgeBrush = new SolidBrush(badgeColor);
            using var badgeBorder = new Pen(Color.FromArgb(30, 30, 30), 1.5f);
            g.FillEllipse(badgeBrush, 20, 18, 10, 10);
            g.DrawEllipse(badgeBorder, 20, 18, 10, 10);
        }

        IntPtr hIcon = bmp.GetHicon();
        try
        {
            using Icon temp = Icon.FromHandle(hIcon);
            return (Icon)temp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }
}

internal static class GraphicsExtensions
{
    public static void FillRoundedRectangle(this Graphics g, Brush brush, float x, float y, float width, float height, float radius)
    {
        using GraphicsPath path = CreateRoundedRectPath(x, y, width, height, radius);
        g.FillPath(brush, path);
    }

    public static void DrawRoundedRectangle(this Graphics g, Pen pen, float x, float y, float width, float height, float radius)
    {
        using GraphicsPath path = CreateRoundedRectPath(x, y, width, height, radius);
        g.DrawPath(pen, path);
    }

    private static GraphicsPath CreateRoundedRectPath(float x, float y, float width, float height, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(x, y, d, d, 180, 90);
        path.AddArc(x + width - d, y, d, d, 270, 90);
        path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
        path.AddArc(x, y + height - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
