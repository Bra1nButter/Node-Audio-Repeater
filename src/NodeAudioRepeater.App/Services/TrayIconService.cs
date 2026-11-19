using System;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace NodeAudioRepeater.App.Services;

/// <summary>
/// Zero-allocation native Win32 System Tray (Notification Area) icon and context menu service.
/// Uses an independent hidden HwndSource and thread-safe Shell_NotifyIconW updates so the tray remains
/// 100% responsive even in Headless Mode when MainWindow is completely unloaded.
/// </summary>
public sealed class TrayIconService : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYCALLBACK = WM_USER + 0x145;
    private const int WM_COMMAND = 0x0111;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_MODIFY = 0x00000001;
    private const uint NIM_DELETE = 0x00000002;

    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;
    private const uint TPM_RIGHTBUTTON = 0x0002;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;

    private const int CMD_RESTORE = 1001;
    private const int CMD_TOGGLE_ENGINE = 1002;
    private const int CMD_RESET_XRUN = 1003;
    private const int CMD_EXIT = 1004;

    private readonly object _notifyLock = new();
    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _isAdded;
    private bool _disposed;
    private string _tooltipText = "Node Audio Repeater";

    public Func<bool>? IsEngineRunningProvider { get; set; }
    public Func<(long Underruns, long Overruns)>? XrunStatsProvider { get; set; }

    public event EventHandler? RestoreRequested;
    public event EventHandler? ToggleEngineRequested;
    public event EventHandler? ResetXrunRequested;
    public event EventHandler? ExitRequested;

    public TrayIconService()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var parameters = new HwndSourceParameters("NodeAudioRepeaterTraySink")
        {
            Width = 0,
            Height = 0,
            PositionX = 0,
            PositionY = 0,
            WindowStyle = 0
        };

        _hwndSource = new HwndSource(parameters);
        _hwnd = _hwndSource.Handle;
        _hwndSource.AddHook(WndProc);
        _hIcon = CreateAppTrayIcon();
    }

    public void Show(string? tooltip = null)
    {
        lock (_notifyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero) return;

            if (!string.IsNullOrWhiteSpace(tooltip))
            {
                _tooltipText = tooltip;
            }

            var data = CreateNotifyIconData();
            if (!_isAdded)
            {
                _isAdded = Shell_NotifyIconW(NIM_ADD, ref data);
            }
            else
            {
                Shell_NotifyIconW(NIM_MODIFY, ref data);
            }
        }
    }

    public void UpdateTooltip(string tooltip)
    {
        if (string.IsNullOrWhiteSpace(tooltip))
            return;

        lock (_notifyLock)
        {
            if (_disposed || _hwnd == IntPtr.Zero)
                return;

            if (string.Equals(_tooltipText, tooltip, StringComparison.Ordinal))
                return;

            _tooltipText = tooltip;
            if (_isAdded)
            {
                var data = CreateNotifyIconData();
                Shell_NotifyIconW(NIM_MODIFY, ref data);
            }
        }
    }

    public void Hide()
    {
        lock (_notifyLock)
        {
            if (!_isAdded || _hwnd == IntPtr.Zero) return;

            var data = CreateNotifyIconData();
            Shell_NotifyIconW(NIM_DELETE, ref data);
            _isAdded = false;
        }
    }

    private NOTIFYICONDATAW CreateNotifyIconData()
    {
        string tip = _tooltipText.Length > 120 ? _tooltipText[..120] : _tooltipText;
        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYCALLBACK,
            hIcon = _hIcon,
            szTip = tip
        };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYCALLBACK)
        {
            int mouseMsg = (int)(lParam.ToInt64() & 0xFFFF);
            if (mouseMsg is WM_LBUTTONUP or WM_LBUTTONDBLCLK)
            {
                handled = true;
                RestoreRequested?.Invoke(this, EventArgs.Empty);
            }
            else if (mouseMsg is WM_RBUTTONUP or WM_CONTEXTMENU)
            {
                handled = true;
                ShowContextMenu(hwnd);
            }
        }
        return IntPtr.Zero;
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        IntPtr hMenu = CreatePopupMenu();
        if (hMenu == IntPtr.Zero) return;

        try
        {
            bool isRunning = IsEngineRunningProvider?.Invoke() ?? false;
            var (underruns, overruns) = XrunStatsProvider?.Invoke() ?? (0, 0);

            AppendMenuW(hMenu, MF_STRING, CMD_RESTORE, "Открыть Node Audio Repeater");
            AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AppendMenuW(hMenu, MF_STRING, CMD_TOGGLE_ENGINE, isRunning ? "⏹ Остановить повторитель" : "▶ Запустить повторитель");
            AppendMenuW(hMenu, MF_STRING, CMD_RESET_XRUN, $"↺ Сбросить XRun ({underruns} / {overruns})");
            AppendMenuW(hMenu, MF_SEPARATOR, 0, null);
            AppendMenuW(hMenu, MF_STRING, CMD_EXIT, "✕ Выход (Закрыть полностью)");

            SetMenuDefaultItem(hMenu, CMD_RESTORE, 0);

            GetCursorPos(out POINT pt);
            SetForegroundWindow(hwnd);

            int selectedCmd = TrackPopupMenuEx(
                hMenu,
                TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_NONOTIFY,
                pt.X,
                pt.Y,
                hwnd,
                IntPtr.Zero);

            PostMessageW(hwnd, WM_COMMAND, IntPtr.Zero, IntPtr.Zero);

            switch (selectedCmd)
            {
                case CMD_RESTORE:
                    RestoreRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CMD_TOGGLE_ENGINE:
                    ToggleEngineRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CMD_RESET_XRUN:
                    ResetXrunRequested?.Invoke(this, EventArgs.Empty);
                    break;
                case CMD_EXIT:
                    ExitRequested?.Invoke(this, EventArgs.Empty);
                    break;
            }
        }
        finally
        {
            DestroyMenu(hMenu);
        }
    }

    private static IntPtr CreateAppTrayIcon()
    {
        const int size = 16;
        uint[] pixels = new uint[size * size];

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                bool isBorder = x == 0 || x == size - 1 || y == 0 || y == size - 1;
                int dy = Math.Abs(y - 8);
                bool isWave = (x >= 3 && x <= 12) && (dy <= (6 - Math.Abs(x - 8)));

                if (isWave)
                {
                    pixels[y * size + x] = 0xFF00D2FF;
                }
                else if (isBorder)
                {
                    pixels[y * size + x] = 0xFF10B981;
                }
                else
                {
                    pixels[y * size + x] = 0xFF14141A;
                }
            }
        }

        IntPtr hColorBmp = CreateBitmap(size, size, 1, 32, pixels);
        IntPtr hMaskBmp = CreateBitmap(size, size, 1, 1, new byte[size * size / 8]);

        var iconInfo = new ICONINFO
        {
            fIcon = true,
            xHotspot = 0,
            yHotspot = 0,
            hbmMask = hMaskBmp,
            hbmColor = hColorBmp
        };

        IntPtr hIcon = CreateIconIndirect(ref iconInfo);
        if (hColorBmp != IntPtr.Zero) DeleteObject(hColorBmp);
        if (hMaskBmp != IntPtr.Zero) DeleteObject(hMaskBmp);
        return hIcon;
    }

    public void Dispose()
    {
        lock (_notifyLock)
        {
            if (_disposed) return;
            _disposed = true;
        }

        try { Hide(); } catch { }

        if (_hIcon != IntPtr.Zero)
        {
            try { DestroyIcon(_hIcon); } catch { }
            _hIcon = IntPtr.Zero;
        }

        _hwnd = IntPtr.Zero;

        if (_hwndSource != null)
        {
            try
            {
                _hwndSource.RemoveHook(WndProc);
                _hwndSource.Dispose();
            }
            catch
            {
            }
            _hwndSource = null;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO
    {
        [MarshalAs(UnmanagedType.Bool)]
        public bool fIcon;
        public uint xHotspot;
        public uint yHotspot;
        public IntPtr hbmMask;
        public IntPtr hbmColor;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Shell_NotifyIconW(uint dwMessage, ref NOTIFYICONDATAW lpData);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, UIntPtr uIDNewItem, string? lpNewItem);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetMenuDefaultItem(IntPtr hMenu, uint uItem, uint fByPos);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern int TrackPopupMenuEx(IntPtr hmenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PostMessageW(IntPtr hWnd, int Msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr CreateIconIndirect(ref ICONINFO piconinfo);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, uint[] lpvBits);

    [DllImport("gdi32.dll", SetLastError = true)]
    private static extern IntPtr CreateBitmap(int nWidth, int nHeight, uint cPlanes, uint cBitsPerPel, byte[] lpvBits);

    [DllImport("gdi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeleteObject(IntPtr hObject);
}