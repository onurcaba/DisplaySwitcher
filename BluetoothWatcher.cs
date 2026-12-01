using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace DisplaySwitcher;

internal sealed record BluetoothDeviceStatus(
    string Name,
    Guid ContainerId,
    bool IsConnected,
    bool IsKeyboard);

internal sealed class BluetoothConnectionSnapshot
{
    public bool HasMatchingDevice { get; init; }
    public bool IsConnected { get; init; }
    public string ActiveDeviceName { get; init; } = string.Empty;
    public IReadOnlyList<BluetoothDeviceStatus> PairedDevices { get; init; } = Array.Empty<BluetoothDeviceStatus>();
}

internal sealed class BluetoothWatcher : IDisposable
{
    private const uint CR_SUCCESS = 0x00000000;
    private const uint CR_BUFFER_SMALL = 0x0000001A;
    private const uint CM_LOCATE_DEVNODE_PHANTOM = 0x00000001;

    private const uint DEVPROP_TYPE_BOOLEAN = 0x00000011;
    private const uint DEVPROP_TYPE_STRING = 0x00000012;
    private const uint DEVPROP_TYPE_GUID = 0x0000000D;

    private static DEVPROPKEY DEVPKEY_Device_DeviceDesc = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 2
    };

    private static DEVPROPKEY DEVPKEY_Device_Class = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 9
    };

    private static DEVPROPKEY DEVPKEY_Device_FriendlyName = new()
    {
        fmtid = new Guid("a45c254e-df1c-4efd-8020-67d146a850e0"),
        pid = 14
    };

    private static DEVPROPKEY DEVPKEY_Device_ContainerId = new()
    {
        fmtid = new Guid("8c7ed206-3f8a-4827-b3ab-ae9e1faefc6c"),
        pid = 2
    };

    private static DEVPROPKEY DEVPKEY_Device_IsConnected = new()
    {
        fmtid = new Guid("83da6326-97a6-4088-9453-a1923f573b29"),
        pid = 15
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct DEVPROPKEY
    {
        public Guid fmtid;
        public uint pid;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEMTIME
    {
        public ushort wYear;
        public ushort wMonth;
        public ushort wDayOfWeek;
        public ushort wDay;
        public ushort wHour;
        public ushort wMinute;
        public ushort wSecond;
        public ushort wMilliseconds;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_SEARCH_PARAMS
    {
        public int dwSize;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnAuthenticated;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnUnknown;
        [MarshalAs(UnmanagedType.Bool)] public bool fReturnConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fIssueInquiry;
        public byte cTimeoutMultiplier;
        public IntPtr hRadio;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct BLUETOOTH_DEVICE_INFO
    {
        public uint dwSize;
        public ulong Address;
        public uint ulClassofDevice;
        [MarshalAs(UnmanagedType.Bool)] public bool fConnected;
        [MarshalAs(UnmanagedType.Bool)] public bool fRemembered;
        [MarshalAs(UnmanagedType.Bool)] public bool fAuthenticated;
        public SYSTEMTIME stLastSeen;
        public SYSTEMTIME stLastUsed;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 248)]
        public string szName;
    }

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_List_SizeW(
        out uint pulLen,
        string? pszFilter,
        uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_Device_ID_ListW(
        string? pszFilter,
        IntPtr Buffer,
        uint BufferLen,
        uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Locate_DevNodeW(
        out uint pdnDevInst,
        string pDeviceID,
        uint ulFlags);

    [DllImport("CfgMgr32.dll", CharSet = CharSet.Unicode)]
    private static extern uint CM_Get_DevNode_PropertyW(
        uint dnDevInst,
        ref DEVPROPKEY PropertyKey,
        out uint PropertyType,
        IntPtr PropertyBuffer,
        ref uint PropertyBufferSize,
        uint ulFlags);

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr BluetoothFindFirstDevice(
        ref BLUETOOTH_DEVICE_SEARCH_PARAMS pbtsp,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool BluetoothFindNextDevice(
        IntPtr hFind,
        ref BLUETOOTH_DEVICE_INFO pbtdi);

    [DllImport("bthprops.cpl", SetLastError = true)]
    private static extern bool BluetoothFindDeviceClose(IntPtr hFind);

    private readonly AppConfig _config;
    private readonly System.Windows.Forms.Timer _pollTimer;
    private readonly System.Windows.Forms.Timer _disconnectDebounceTimer;
    private readonly DeviceChangeMessageWindow _messageWindow;

    private bool? _lastReportedConnected;
    private bool _disposed;

    public event Action<bool, string>? ConnectionChanged;
    public event Action<BluetoothConnectionSnapshot>? SnapshotUpdated;

    public BluetoothWatcher(AppConfig config)
    {
        _config = config;

        _messageWindow = new DeviceChangeMessageWindow(OnHardwareDeviceChange);

        _pollTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Max(500, _config.BluetoothPollIntervalMs)
        };
        _pollTimer.Tick += (_, _) => EvaluateNow();

        _disconnectDebounceTimer = new System.Windows.Forms.Timer
        {
            Interval = Math.Max(250, _config.BluetoothDisconnectDelayMs)
        };
        _disconnectDebounceTimer.Tick += OnDisconnectDebounceElapsed;
    }

    public void Start()
    {
        EvaluateNow(forceNotifyInitial: true);
        _pollTimer.Start();
    }

    public BluetoothConnectionSnapshot QuerySnapshot()
    {
        List<BluetoothDeviceStatus> devices = EnumerateBluetoothDevices();
        string filter = (_config.BluetoothDeviceName ?? string.Empty).Trim();

        List<BluetoothDeviceStatus> candidates;
        if (!string.IsNullOrEmpty(filter))
        {
            candidates = devices
                .Where(d => d.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }
        else
        {
            candidates = devices.Where(d => d.IsKeyboard).ToList();
        }

        BluetoothDeviceStatus? connectedMatch = candidates.FirstOrDefault(d => d.IsConnected);
        bool isConnected = connectedMatch != null;
        string displayName = connectedMatch?.Name
            ?? candidates.FirstOrDefault()?.Name
            ?? filter;

        return new BluetoothConnectionSnapshot
        {
            HasMatchingDevice = candidates.Count > 0,
            IsConnected = isConnected,
            ActiveDeviceName = displayName,
            PairedDevices = devices
        };
    }

    public void ForceReevaluate()
    {
        _disconnectDebounceTimer.Stop();
        _lastReportedConnected = null;
        EvaluateNow(forceNotifyInitial: true);
    }

    private void OnHardwareDeviceChange()
    {
        if (_disposed)
            return;

        EvaluateNow();
    }

    private void EvaluateNow(bool forceNotifyInitial = false)
    {
        if (_disposed)
            return;

        BluetoothConnectionSnapshot snapshot = QuerySnapshot();
        SnapshotUpdated?.Invoke(snapshot);

        // Eşleşmiş hedef cihaz hiç yoksa başlangıçta yanlışlıkla ekran değiştirmesin
        if (!snapshot.HasMatchingDevice)
            return;

        if (snapshot.IsConnected)
        {
            // Bağlandığı an bekleyen kopma zamanlayıcısını iptal et ve hemen bildir
            _disconnectDebounceTimer.Stop();

            if (forceNotifyInitial || _lastReportedConnected != true)
            {
                _lastReportedConnected = true;
                ConnectionChanged?.Invoke(true, snapshot.ActiveDeviceName);
            }
        }
        else
        {
            if (forceNotifyInitial && _lastReportedConnected == null)
            {
                _lastReportedConnected = false;
                ConnectionChanged?.Invoke(false, snapshot.ActiveDeviceName);
                return;
            }

            if (_lastReportedConnected == true && !_disconnectDebounceTimer.Enabled)
            {
                _disconnectDebounceTimer.Interval = Math.Max(250, _config.BluetoothDisconnectDelayMs);
                _disconnectDebounceTimer.Start();
            }
        }
    }

    private void OnDisconnectDebounceElapsed(object? sender, EventArgs e)
    {
        _disconnectDebounceTimer.Stop();
        if (_disposed)
            return;

        BluetoothConnectionSnapshot snapshot = QuerySnapshot();
        SnapshotUpdated?.Invoke(snapshot);

        if (snapshot.HasMatchingDevice && !snapshot.IsConnected && _lastReportedConnected != false)
        {
            _lastReportedConnected = false;
            ConnectionChanged?.Invoke(false, snapshot.ActiveDeviceName);
        }
    }

    private static List<BluetoothDeviceStatus> EnumerateBluetoothDevices()
    {
        List<string> allIds = GetAllDeviceInstanceIds();

        // 1. Hangi ContainerId'lerin gerçek bir Klavye (Class == "Keyboard") barındırdığını bul
        var keyboardContainers = new HashSet<Guid>();
        foreach (string id in allIds)
        {
            if (!id.StartsWith("HID\\", StringComparison.OrdinalIgnoreCase) &&
                !id.StartsWith("BTHENUM\\", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (CM_Locate_DevNodeW(out uint devInst, id, CM_LOCATE_DEVNODE_PHANTOM) != CR_SUCCESS)
                continue;

            string devClass = GetStringProperty(devInst, ref DEVPKEY_Device_Class);
            if (devClass.Equals("Keyboard", StringComparison.OrdinalIgnoreCase))
            {
                if (TryGetGuidProperty(devInst, ref DEVPKEY_Device_ContainerId, out Guid containerId) &&
                    containerId != Guid.Empty)
                {
                    keyboardContainers.Add(containerId);
                }
            }
        }

        // 2. BTHLE\Dev_... (BLE) ve BTHENUM\Dev_... (Classic BT) kök cihazlarını topla
        var byContainerOrName = new Dictionary<string, BluetoothDeviceStatus>(StringComparer.OrdinalIgnoreCase);

        foreach (string id in allIds)
        {
            bool isBle = id.StartsWith("BTHLE\\Dev_", StringComparison.OrdinalIgnoreCase);
            bool isClassic = id.StartsWith("BTHENUM\\Dev_", StringComparison.OrdinalIgnoreCase);
            if (!isBle && !isClassic)
                continue;

            if (CM_Locate_DevNodeW(out uint devInst, id, CM_LOCATE_DEVNODE_PHANTOM) != CR_SUCCESS)
                continue;

            string name = GetStringProperty(devInst, ref DEVPKEY_Device_FriendlyName);
            if (string.IsNullOrWhiteSpace(name))
                name = GetStringProperty(devInst, ref DEVPKEY_Device_DeviceDesc);

            if (string.IsNullOrWhiteSpace(name))
                continue;

            TryGetGuidProperty(devInst, ref DEVPKEY_Device_ContainerId, out Guid containerId);
            bool isConnected = GetBoolProperty(devInst, ref DEVPKEY_Device_IsConnected);
            bool isKeyboard = (containerId != Guid.Empty && keyboardContainers.Contains(containerId))
                              || LooksLikeKeyboardName(name);

            string key = containerId != Guid.Empty ? containerId.ToString() : name;
            if (byContainerOrName.TryGetValue(key, out BluetoothDeviceStatus? existing))
            {
                byContainerOrName[key] = new BluetoothDeviceStatus(
                    existing.Name,
                    existing.ContainerId != Guid.Empty ? existing.ContainerId : containerId,
                    existing.IsConnected || isConnected,
                    existing.IsKeyboard || isKeyboard);
            }
            else
            {
                byContainerOrName[key] = new BluetoothDeviceStatus(name.Trim(), containerId, isConnected, isKeyboard);
            }
        }

        // 3. Classic Bluetooth API ile ek doğrulama
        MergeClassicBluetoothDevices(byContainerOrName);

        return byContainerOrName.Values
            .OrderByDescending(d => d.IsKeyboard)
            .ThenByDescending(d => d.IsConnected)
            .ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static void MergeClassicBluetoothDevices(Dictionary<string, BluetoothDeviceStatus> map)
    {
        try
        {
            var search = new BLUETOOTH_DEVICE_SEARCH_PARAMS
            {
                dwSize = Marshal.SizeOf<BLUETOOTH_DEVICE_SEARCH_PARAMS>(),
                fReturnAuthenticated = true,
                fReturnRemembered = true,
                fReturnConnected = true,
                fReturnUnknown = false,
                fIssueInquiry = false,
                cTimeoutMultiplier = 0,
                hRadio = IntPtr.Zero
            };

            var info = new BLUETOOTH_DEVICE_INFO
            {
                dwSize = (uint)Marshal.SizeOf<BLUETOOTH_DEVICE_INFO>()
            };

            IntPtr hFind = BluetoothFindFirstDevice(ref search, ref info);
            if (hFind == IntPtr.Zero)
                return;

            try
            {
                do
                {
                    string name = (info.szName ?? string.Empty).Trim();
                    if (string.IsNullOrEmpty(name))
                        continue;

                    // Major Class 0x05 (Peripheral) & Minor bit 0x40 (Keyboard)
                    uint majorClass = (info.ulClassofDevice >> 8) & 0x1F;
                    uint minorBits = (info.ulClassofDevice >> 2) & 0x3F;
                    bool codKeyboard = majorClass == 0x05 && (minorBits & 0x10) != 0;
                    bool isKeyboard = codKeyboard || LooksLikeKeyboardName(name);

                    string? existingKey = map.Keys.FirstOrDefault(k =>
                        map[k].Name.Equals(name, StringComparison.OrdinalIgnoreCase));

                    if (existingKey != null)
                    {
                        BluetoothDeviceStatus cur = map[existingKey];
                        map[existingKey] = cur with
                        {
                            IsConnected = cur.IsConnected || info.fConnected,
                            IsKeyboard = cur.IsKeyboard || isKeyboard
                        };
                    }
                    else
                    {
                        map[name] = new BluetoothDeviceStatus(name, Guid.Empty, info.fConnected, isKeyboard);
                    }
                }
                while (BluetoothFindNextDevice(hFind, ref info));
            }
            finally
            {
                BluetoothFindDeviceClose(hFind);
            }
        }
        catch
        {
            // Bluetooth radyo kapalıysa veya sürücü yoksa sessizce geç
        }
    }

    private static bool LooksLikeKeyboardName(string name)
    {
        return name.Contains("keyboard", StringComparison.OrdinalIgnoreCase)
            || name.Contains("klavye", StringComparison.OrdinalIgnoreCase)
            || name.Contains("mx keys", StringComparison.OrdinalIgnoreCase)
            || name.Contains("keychron", StringComparison.OrdinalIgnoreCase);
    }

    private static List<string> GetAllDeviceInstanceIds()
    {
        var result = new List<string>();
        if (CM_Get_Device_ID_List_SizeW(out uint len, null, 0) != CR_SUCCESS || len == 0)
            len = 8192;
        else
            len += 256;

        for (int attempt = 0; attempt < 3; attempt++)
        {
            IntPtr buffer = Marshal.AllocHGlobal((int)(len * 2));
            try
            {
                uint cr = CM_Get_Device_ID_ListW(null, buffer, len, 0);
                if (cr == CR_SUCCESS)
                {
                    int offset = 0;
                    while (true)
                    {
                        string? item = Marshal.PtrToStringUni(IntPtr.Add(buffer, offset));
                        if (string.IsNullOrEmpty(item))
                            break;

                        result.Add(item);
                        offset += (item.Length + 1) * 2;
                    }
                    break;
                }

                if (cr == CR_BUFFER_SMALL)
                {
                    len *= 2;
                    continue;
                }

                break;
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        return result;
    }

    private static string GetStringProperty(uint devInst, ref DEVPROPKEY key)
    {
        uint size = 0;
        uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, IntPtr.Zero, ref size, 0);
        if ((cr != CR_BUFFER_SMALL && cr != CR_SUCCESS) || size == 0)
            return string.Empty;

        IntPtr buffer = Marshal.AllocHGlobal((int)size);
        try
        {
            cr = CM_Get_DevNode_PropertyW(devInst, ref key, out propType, buffer, ref size, 0);
            if (cr == CR_SUCCESS && propType == DEVPROP_TYPE_STRING)
            {
                return Marshal.PtrToStringUni(buffer) ?? string.Empty;
            }
            return string.Empty;
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    private static bool TryGetGuidProperty(uint devInst, ref DEVPROPKEY key, out Guid value)
    {
        uint size = 16;
        IntPtr buffer = Marshal.AllocHGlobal(16);
        try
        {
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, buffer, ref size, 0);
            if (cr == CR_SUCCESS && propType == DEVPROP_TYPE_GUID && size == 16)
            {
                byte[] bytes = new byte[16];
                Marshal.Copy(buffer, bytes, 0, 16);
                value = new Guid(bytes);
                return true;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        value = Guid.Empty;
        return false;
    }

    private static bool GetBoolProperty(uint devInst, ref DEVPROPKEY key)
    {
        uint size = 1;
        IntPtr buffer = Marshal.AllocHGlobal(4);
        try
        {
            uint cr = CM_Get_DevNode_PropertyW(devInst, ref key, out uint propType, buffer, ref size, 0);
            if (cr == CR_SUCCESS && propType == DEVPROP_TYPE_BOOLEAN && size >= 1)
            {
                return Marshal.ReadByte(buffer) != 0;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _pollTimer.Stop();
        _pollTimer.Dispose();
        _disconnectDebounceTimer.Stop();
        _disconnectDebounceTimer.Dispose();
        _messageWindow.Dispose();
    }

    /// <summary>
    /// Klavye ve Bluetooth donanım değişikliklerinde (WM_DEVICECHANGE) sıfır gecikmeyle haberdar olmak için gizli mesaj penceresi.
    /// </summary>
    private sealed class DeviceChangeMessageWindow : NativeWindow, IDisposable
    {
        private const int WM_DEVICECHANGE = 0x0219;
        private const int DBT_DEVNODES_CHANGED = 0x0007;
        private const int DBT_DEVICEARRIVAL = 0x8000;
        private const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
        private const int DBT_DEVTYP_DEVICEINTERFACE = 0x00000005;
        private const int DEVICE_NOTIFY_WINDOW_HANDLE = 0x00000000;

        private static readonly Guid GUID_DEVINTERFACE_KEYBOARD = new("884b96c3-56ef-11d1-bc8c-00a0c91405dd");

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct DEV_BROADCAST_DEVICEINTERFACE
        {
            public int dbcc_size;
            public int dbcc_devicetype;
            public int dbcc_reserved;
            public Guid dbcc_classguid;
            public char dbcc_name;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr RegisterDeviceNotification(IntPtr hRecipient, ref DEV_BROADCAST_DEVICEINTERFACE notificationFilter, int flags);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterDeviceNotification(IntPtr handle);

        private readonly Action _onDeviceChange;
        private IntPtr _notificationHandle = IntPtr.Zero;

        public DeviceChangeMessageWindow(Action onDeviceChange)
        {
            _onDeviceChange = onDeviceChange;
            CreateHandle(new CreateParams());

            var filter = new DEV_BROADCAST_DEVICEINTERFACE
            {
                dbcc_size = Marshal.SizeOf<DEV_BROADCAST_DEVICEINTERFACE>(),
                dbcc_devicetype = DBT_DEVTYP_DEVICEINTERFACE,
                dbcc_classguid = GUID_DEVINTERFACE_KEYBOARD
            };

            _notificationHandle = RegisterDeviceNotification(Handle, ref filter, DEVICE_NOTIFY_WINDOW_HANDLE);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);

            if (m.Msg == WM_DEVICECHANGE)
            {
                int eventType = unchecked((int)m.WParam.ToInt64());
                if (eventType == DBT_DEVICEARRIVAL ||
                    eventType == DBT_DEVICEREMOVECOMPLETE ||
                    eventType == DBT_DEVNODES_CHANGED)
                {
                    _onDeviceChange();
                }
            }
        }

        public void Dispose()
        {
            if (_notificationHandle != IntPtr.Zero)
            {
                UnregisterDeviceNotification(_notificationHandle);
                _notificationHandle = IntPtr.Zero;
            }

            if (Handle != IntPtr.Zero)
            {
                DestroyHandle();
            }
        }
    }
}
