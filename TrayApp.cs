using System.Runtime.InteropServices;

namespace RazerBatteryTray;

/// <summary>
/// Icône de zone de notification en Win32 pur (Shell_NotifyIcon, boucle de
/// messages, menu popup) — pas de WinForms, pour une empreinte mémoire
/// minimale sous NativeAOT.
/// </summary>
internal static class TrayApp
{
    private const int RefreshIntervalMs = 60_000;

    private const uint WM_DESTROY = 0x0002;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_TIMER = 0x0113;
    private const uint WM_LBUTTONDBLCLK = 0x0203;
    private const uint WM_RBUTTONUP = 0x0205;
    private const uint WM_APP_TRAY = 0x8001;    // callback de l'icône
    private const uint WM_APP_UPDATED = 0x8002; // lecture batterie terminée

    private const int CmdRefresh = 100;
    private const int CmdStartup = 101;
    private const int CmdQuit = 102;

    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4;
    private const uint NIM_ADD = 0x0, NIM_MODIFY = 0x1, NIM_DELETE = 0x2;

    private const uint MF_STRING = 0x0, MF_GRAYED = 0x1, MF_CHECKED = 0x8, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100;

    #region P/Invoke

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSW
    {
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra, cbWndExtra;
        public IntPtr hInstance, hIcon, hCursor, hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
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
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState, dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam, lParam;
        public uint time;
        public int ptX, ptY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassW(ref WNDCLASSW wc);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MSG msg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MSG msg);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int exitCode);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern IntPtr SetTimer(IntPtr hWnd, IntPtr id, uint elapse, IntPtr callback);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr menu, uint flags, nint id, string? item);
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr menu);
    [DllImport("user32.dll")] private static extern int TrackPopupMenu(IntPtr menu, uint flags, int x, int y, int reserved, IntPtr hWnd, IntPtr rect);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT point);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? name);
    [DllImport("kernel32.dll")] private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr min, IntPtr max);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATAW data);

    #endregion

    // Le délégué doit rester référencé tant que la fenêtre existe.
    private static readonly WndProcDelegate WndProcKeepAlive = WndProc;

    private static IntPtr _hwnd;
    private static IntPtr _hIcon;

    private static readonly Lock StateLock = new();
    private static List<BatteryStatus> _devices = [];
    private static string _updatedAt = "jamais";
    private static int _refreshing;

    public static void Run()
    {
        var wc = new WNDCLASSW
        {
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(WndProcKeepAlive),
            hInstance = GetModuleHandleW(null),
            lpszClassName = "RazerBatteryTrayWnd",
        };
        RegisterClassW(ref wc);

        _hwnd = CreateWindowExW(0, wc.lpszClassName, "", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, wc.hInstance, IntPtr.Zero);

        AddTrayIcon();
        SetTimer(_hwnd, 1, RefreshIntervalMs, IntPtr.Zero);
        StartRefresh();

        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }

        RemoveTrayIcon();
    }

    private static IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case WM_TIMER:
                StartRefresh();
                return IntPtr.Zero;

            case WM_APP_TRAY:
                switch ((uint)lParam)
                {
                    case WM_RBUTTONUP:
                        ShowMenu();
                        break;
                    case WM_LBUTTONDBLCLK:
                        StartRefresh();
                        break;
                }
                return IntPtr.Zero;

            case WM_APP_UPDATED:
                UpdateTrayIcon();
                Interlocked.Exchange(ref _refreshing, 0);
                // Rend à Windows la mémoire inutilisée entre deux cycles.
                SetProcessWorkingSetSize(GetCurrentProcess(), new IntPtr(-1), new IntPtr(-1));
                return IntPtr.Zero;

            case WM_DESTROY:
                PostQuitMessage(0);
                return IntPtr.Zero;
        }

        return DefWindowProcW(hWnd, msg, wParam, lParam);
    }

    private static void StartRefresh()
    {
        if (Interlocked.Exchange(ref _refreshing, 1) == 1)
            return;

        ThreadPool.QueueUserWorkItem(_ =>
        {
            var devices = RazerBattery.ReadAll();
            if (devices.Count == 0)
            {
                var bt = BluetoothBattery.TryRead();
                if (bt is not null)
                    devices.Add(bt);
            }

            lock (StateLock)
            {
                _devices = devices;
                _updatedAt = DateTime.Now.ToString("HH:mm:ss");
            }
            PostMessageW(_hwnd, WM_APP_UPDATED, IntPtr.Zero, IntPtr.Zero);
        });
    }

    private static void AddTrayIcon()
    {
        var data = BuildIconData("Razer : recherche…", IconRenderer.Render(null, charging: false));
        Shell_NotifyIconW(NIM_ADD, ref data);
    }

    private static void UpdateTrayIcon()
    {
        List<BatteryStatus> devices;
        lock (StateLock) devices = _devices;

        string tip;
        IntPtr icon;
        if (devices.Count == 0)
        {
            tip = "Razer : aucun périphérique";
            icon = IconRenderer.Render(null, charging: false);
        }
        else
        {
            // L'icône montre la batterie la plus faible (la plus urgente).
            var worst = devices[0];
            foreach (var d in devices)
                if (d.Percent < worst.Percent)
                    worst = d;
            icon = IconRenderer.Render(worst.Percent, worst.Charging);

            tip = string.Join("\n", devices.Select(d => $"{d.Name} : {d.Percent} %{(d.Charging ? " ⚡" : "")}"));
            if (tip.Length > 127)
                tip = tip[..127];
        }

        var data = BuildIconData(tip, icon);
        Shell_NotifyIconW(NIM_MODIFY, ref data);
    }

    private static NOTIFYICONDATAW BuildIconData(string tip, IntPtr icon)
    {
        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
        _hIcon = icon;

        return new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_APP_TRAY,
            hIcon = icon,
            szTip = tip,
            szInfo = "",
            szInfoTitle = "",
        };
    }

    private static void RemoveTrayIcon()
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = _hwnd,
            uID = 1,
            szTip = "",
            szInfo = "",
            szInfoTitle = "",
        };
        Shell_NotifyIconW(NIM_DELETE, ref data);
        if (_hIcon != IntPtr.Zero)
            DestroyIcon(_hIcon);
    }

    private static void ShowMenu()
    {
        List<BatteryStatus> devices;
        string updatedAt;
        lock (StateLock)
        {
            devices = _devices;
            updatedAt = _updatedAt;
        }

        var menu = CreatePopupMenu();
        try
        {
            if (devices.Count == 0)
            {
                AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, "Aucun périphérique Razer");
            }
            else
            {
                foreach (var d in devices)
                    AppendMenuW(menu, MF_STRING | MF_GRAYED, 0,
                        $"{d.Name} : {d.Percent} %{(d.Charging ? " (en charge)" : "")} — {d.Source}");
            }
            AppendMenuW(menu, MF_STRING | MF_GRAYED, 0, $"Mis à jour à {updatedAt}");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdRefresh, "Rafraîchir maintenant");
            AppendMenuW(menu, MF_STRING | (StartupManager.IsEnabled() ? MF_CHECKED : 0), CmdStartup, "Démarrer avec Windows");
            AppendMenuW(menu, MF_SEPARATOR, 0, null);
            AppendMenuW(menu, MF_STRING, CmdQuit, "Quitter");

            // SetForegroundWindow requis, sinon le menu ne se ferme pas au clic ailleurs.
            SetForegroundWindow(_hwnd);
            GetCursorPos(out var pt);
            var cmd = TrackPopupMenu(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);

            switch (cmd)
            {
                case CmdRefresh:
                    StartRefresh();
                    break;
                case CmdStartup:
                    if (StartupManager.IsEnabled()) StartupManager.Disable();
                    else StartupManager.Enable();
                    break;
                case CmdQuit:
                    PostMessageW(_hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    break;
            }
        }
        finally { DestroyMenu(menu); }
    }
}
