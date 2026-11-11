using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace GameUIStudio.Host.Services;

/// <summary>
/// 托盘图标：直接调用 Shell_NotifyIcon，不依赖 WinForms 的 NotifyIcon 包装。
///
/// 之所以要自己写：
///   1. WinForms.NotifyIcon 在 Shell_NotifyIcon 失败时会静默吞掉错误，
///      代码里 Visible=true 但系统那边什么都没发生，用户完全无从判断。
///   2. 图标 HICON 的创建方式也有坑：GetHicon + FromHandle + Clone + DestroyIcon
///      在某些路径下会让克隆出来的 Icon 复用同一个句柄，DestroyIcon 之后图标失效。
///
/// 这里把每一步的结果都写进 tray.log，失败时能直接看到 Windows 的错误码。
/// </summary>
internal sealed class TrayIconService : IDisposable
{
    private const int NIM_ADD = 0;
    private const int NIM_MODIFY = 1;
    private const int NIM_DELETE = 2;
    private const int NIF_MESSAGE = 0x01;
    private const int NIF_ICON = 0x02;
    private const int NIF_TIP = 0x04;
    private const int NIF_INFO = 0x10;
    private const int NIF_SHOWTIP = 0x80;

    /// <summary>托盘图标回调消息号。窗口 WndProc 里要处理同一个值。</summary>
    public const int WM_TRAYICON = 0x0400 + 0x51;

    /// <summary>
    /// 第二个实例启动时投递给已有窗口的消息，让它把主窗口唤回前台。
    /// 用 WM_APP 段的自定义消息，避免和系统消息号冲突。
    /// </summary>
    public const int WM_SHOW_MAIN_WINDOW = 0x0400 + 0x52;

    // WM_TRAYICON 的 lParam 低 16 位
    public const int WM_LBUTTONUP = 0x0202;
    public const int WM_LBUTTONDBLCLK = 0x0203;
    public const int WM_RBUTTONUP = 0x0205;

    private const int NOTIFYICON_VERSION_4 = 4;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public int uFlags;
        public int uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public int dwState;
        public int dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public int uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public int dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONIDENTIFIER
    {
        public int cbSize;
        public IntPtr hWnd;
        public int uID;
        public Guid guidItem;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool Shell_NotifyIcon(int message, ref NOTIFYICONDATA data);

    [DllImport("shell32.dll", SetLastError = true)]
    private static extern int Shell_NotifyIconGetRect(ref NOTIFYICONIDENTIFIER identifier, out RECT rect);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string message);

    private readonly IntPtr _ownerHandle;
    private NOTIFYICONDATA _data;
    private Icon? _icon;
    private bool _added;
    private readonly uint _taskbarCreatedMessage;

    public bool IsRegistered => _added;

    /// <summary>图标被系统清除（explorer 重启）后重新注册成功时触发。</summary>
    public event Action? Recreated;

    public TrayIconService(IntPtr ownerHandle, string tooltip)
    {
        _ownerHandle = ownerHandle;
        _icon = LoadIcon();

        // explorer 崩溃重启后会广播 TaskbarCreated，收到后必须重新 NIM_ADD，
        // 否则图标永久消失。窗口 WndProc 里用同一个消息号比对。
        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        _data = new NOTIFYICONDATA
        {
            cbSize = Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = ownerHandle,
            // uID = 0 表示「用 hWnd 做图标标识」。比固定常量更好：Windows 的
            // 折叠/排序设置按 (exePath, uID) 归档，固定 uID 会随打包目录变化产生
            // 多份互不相干的记录，每份都默认折叠。
            uID = 0,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _icon?.Handle ?? IntPtr.Zero,
            szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip,
        };
    }

    /// <summary>TaskbarCreated 的消息号，窗口侧用它判断是否要重新注册。</summary>
    public uint TaskbarCreatedMessage => _taskbarCreatedMessage;

    /// <summary>注册图标，返回是否成功。失败原因写进 tray.log。</summary>
    public bool TryAdd()
    {
        if (_icon is null) { Log("图标对象为空"); return false; }

        Log($"诊断：{DescribeEnvironment()}");

        _added = Shell_NotifyIcon(NIM_ADD, ref _data);
        var error = Marshal.GetLastWin32Error();
        Log($"NIM_ADD ok={_added} err={error} ({DescribeError(error)}) hIcon=0x{_data.hIcon.ToInt64():X}");

        if (!_added) return false;

        // 切到 v4 协议：回调消息的 lParam 才是鼠标事件，wParam 低位是图标 ID。
        // 不切的话 lParam 直接是鼠标消息，托盘交互仍可用但要按老方式解析。
        _data.uTimeoutOrVersion = NOTIFYICON_VERSION_4;
        var versioned = Shell_NotifyIcon(NIM_MODIFY, ref _data);
        Log($"NIM_SETVERSION ok={versioned}");

        var identifier = new NOTIFYICONIDENTIFIER
        {
            cbSize = Marshal.SizeOf<NOTIFYICONIDENTIFIER>(),
            hWnd = _ownerHandle,
            uID = _data.uID,
        };
        var hr = Shell_NotifyIconGetRect(ref identifier, out var rect);
        if (hr == 0)
            Log($"图标已被系统接收，位置 {rect.Left},{rect.Top} " +
                $"{rect.Right - rect.Left}x{rect.Bottom - rect.Top}");
        else
            Log($"图标注册成功但查询不到位置 hr=0x{hr:X8}（可能被折叠进溢出区）");

        return true;
    }

    public void SetTooltip(string tooltip)
    {
        if (!_added) return;
        _data.szTip = tooltip.Length > 120 ? tooltip[..120] : tooltip;
        _data.uFlags = NIF_TIP | NIF_SHOWTIP;
        Shell_NotifyIcon(NIM_MODIFY, ref _data);
        _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
    }

    public void ShowBalloon(string title, string text)
    {
        if (!_added) return;
        _data.uFlags = NIF_INFO;
        _data.szInfoTitle = title;
        _data.szInfo = text;
        _data.dwInfoFlags = 0x1;
        Shell_NotifyIcon(NIM_MODIFY, ref _data);
        _data.uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP;
    }

    /// <summary>
    /// explorer 重启后重新注册图标。窗口收到 TaskbarCreated 时调用。
    /// </summary>
    public bool Recreate()
    {
        if (_icon is null) return false;
        _added = false;
        var ok = TryAdd();
        Log($"TaskbarCreated 重注册 ok={ok}");
        if (ok) Recreated?.Invoke();
        return ok;
    }

    /// <summary>按当前 DPI 取最合适的图标尺寸，托盘用 16/20/24，任务栏用 32。</summary>
    private static Icon? LoadIcon()
    {
        try
        {
            // 从程序资源里取，和窗口/任务栏用的是同一份 .ico。
            var resource = System.Windows.Application.GetResourceStream(
                new Uri("Assets/app.ico", UriKind.Relative));
            if (resource is not null)
            {
                using var stream = resource.Stream;
                return new Icon(stream);
            }
            Log("资源 Assets/app.ico 未找到，回退到系统图标");
        }
        catch (Exception error)
        {
            Log($"读取资源图标失败：{error.Message}");
        }

        // 回退：exe 自带的图标（ApplicationIcon 编译进去的那份）
        try
        {
            var exe = Environment.ProcessPath;
            if (!string.IsNullOrEmpty(exe))
            {
                var icon = Icon.ExtractAssociatedIcon(exe);
                if (icon is not null) return icon;
            }
        }
        catch (Exception error)
        {
            Log($"读取 exe 图标失败：{error.Message}");
        }

        return null;
    }

    public void Dispose()
    {
        if (_added)
        {
            Shell_NotifyIcon(NIM_DELETE, ref _data);
            Log("NIM_DELETE done");
            _added = false;
        }
        _icon?.Dispose();
        _icon = null;
    }

    private static string DescribeError(int code) => code switch
    {
        0 => "SUCCESS",
        5 => "ERROR_ACCESS_DENIED（进程完整性级别或策略不允许注册托盘图标）",
        87 => "ERROR_INVALID_PARAMETER（结构体大小或字段不正确）",
        1460 => "ERROR_TIMEOUT",
        _ => "未知错误",
    };

    /// <summary>
    /// 记录环境信息，便于判断 err=5 是「进程被降权」还是「explorer 不在同一桌面会话」。
    /// </summary>
    private static string DescribeEnvironment()
    {
        var parts = new List<string>();
        try
        {
            var session = System.Diagnostics.Process.GetCurrentProcess().SessionId;
            parts.Add("session=" + session);

            var explorer = System.Diagnostics.Process.GetProcessesByName("explorer");
            parts.Add("explorer进程数=" + explorer.Length);
            if (explorer.Length > 0) parts.Add("explorer.session=" + explorer[0].SessionId);

            parts.Add("交互桌面=" + (Environment.UserInteractive ? "是" : "否"));
            parts.Add("用户名=" + Environment.UserName);
        }
        catch (Exception error)
        {
            parts.Add("环境读取失败:" + error.Message);
        }
        return string.Join(" ", parts);
    }

    private static void Log(string message)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.LogsDirectory);
            File.AppendAllText(
                Path.Combine(AppPaths.LogsDirectory, "tray.log"),
                $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不影响功能
        }
    }
}
