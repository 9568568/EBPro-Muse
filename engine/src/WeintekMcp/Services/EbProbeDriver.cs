using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

namespace WeintekMcp.Services;

public sealed class EbProbeDriver
{
    public static string DefaultEbProExe => ResolveEbProFile("EasyBuilder Pro.exe");
    public static string DefaultGuiE30Exe => ResolveEbProFile("gui_e30.exe");
    public static string DefaultProbeOutDir =>
        Environment.GetEnvironmentVariable("WEINTEK_MCP_OUT_DIR")
        ?? Path.Combine(Path.GetTempPath(), "weintek-mcp-output");

    private static string ResolveEbProFile(string fileName)
    {
        var envDir = Environment.GetEnvironmentVariable("EBPRO_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
        {
            var p = Path.Combine(envDir, fileName);
            if (File.Exists(p)) return p;
        }
        var candidates = new[]
        {
            @"C:\EBpro",
            @"D:\EBpro",
            @"D:\EBPRO\EBpro",
            @"C:\Program Files (x86)\Weintek\EBpro",
            @"C:\Program Files\Weintek\EBpro"
        };
        foreach (var dir in candidates)
        {
            var p = Path.Combine(dir, fileName);
            if (File.Exists(p)) return p;
        }
        return Path.Combine(@"C:\EBpro", fileName);
    }

    private static readonly string[] TargetProcessNames =
    [
        "EasyBuilder Pro",
        "gui_e30",
        "EasySimulator",
        "com_e30",
        "com_c30",
        "RecipeEditor",
        "DatabaseEditor",
        "EasyConverter"
    ];

    private const int SW_RESTORE = 9;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint WM_CLOSE = 0x0010;
    private const uint WM_SETTEXT = 0x000C;
    private const uint WM_COMMAND = 0x0111;
    private const uint WM_MDIACTIVATE = 0x0222;
    private const uint BM_CLICK = 0x00F5;
    private const uint LB_SETCURSEL = 0x0186;
    private const uint LB_GETCURSEL = 0x0188;
    private const uint LB_GETTEXT = 0x0189;
    private const uint LB_GETTEXTLEN = 0x018A;
    private const uint LB_GETCOUNT = 0x018B;
    private const uint LB_GETITEMDATA = 0x0199;
    private const int LBN_SELCHANGE = 1;
    private const uint PW_RENDERFULLCONTENT = 0x00000002;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const uint GW_OWNER = 4;

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetDlgCtrlID(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, string lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, StringBuilder lParam);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr hWnd, uint Msg, IntPtr wParam, IntPtr lParam);

    // Win32 Clipboard APIs (lossless raw format access)
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr hWndNewOwner);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder lpszFormatName, int cchMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string lpszFormat);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint uFormat);
    [DllImport("user32.dll")] private static extern IntPtr SetClipboardData(uint uFormat, IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalAlloc(uint uFlags, UIntPtr dwBytes);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr hMem);
    [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr hMem);

    private static readonly TreeWalker Walker = TreeWalker.ControlViewWalker;

    private static T RunOnMta<T>(Func<T> action, int timeoutMs = 8000)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.MTA)
            return action();

        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { error = ex; }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
        if (!thread.Join(timeoutMs))
            throw new TimeoutException($"UIA MTA call timed out after {timeoutMs}ms (target control may not support deep UIA).");
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return result!;
    }

    private static T RunOnSta<T>(Func<T> action)
    {
        if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
            return action();

        T? result = default;
        Exception? error = null;
        var thread = new Thread(() =>
        {
            try { result = action(); }
            catch (Exception ex) { error = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (error is not null) throw new InvalidOperationException(error.Message, error);
        return result!;
    }

    private static string GetWinClass(IntPtr hWnd)
    {
        var sb = new StringBuilder(256);
        GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static string GetWinText(IntPtr hWnd)
    {
        var sb = new StringBuilder(512);
        GetWindowText(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    private static IntPtr ParseHwnd(string? hwndHex)
    {
        if (string.IsNullOrWhiteSpace(hwndHex)) return IntPtr.Zero;
        var s = hwndHex.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return long.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var val)
            ? new IntPtr(val)
            : IntPtr.Zero;
    }

    private static string FormatHwnd(IntPtr h) => $"0x{h.ToInt64():X}";

    private static object RectObj(RECT r) => new
    {
        left = r.Left,
        top = r.Top,
        right = r.Right,
        bottom = r.Bottom,
        width = r.Right - r.Left,
        height = r.Bottom - r.Top
    };

    private static T? Safe<T>(Func<T> f)
    {
        try { return f(); }
        catch { return default; }
    }

    public object ProbeWindows(bool includeHidden = false)
    {
        var procs = new List<object>();
        var pidMap = new Dictionary<uint, string>();

        foreach (var name in TargetProcessNames)
        {
            foreach (var p in Process.GetProcessesByName(name))
            {
                pidMap[(uint)p.Id] = p.ProcessName;
                procs.Add(new
                {
                    pid = p.Id,
                    processName = p.ProcessName,
                    mainWindowTitle = Safe(() => p.MainWindowTitle) ?? "",
                    mainWindowHandle = FormatHwnd(Safe(() => p.MainWindowHandle))
                });
            }
        }

        var windows = new List<object>();
        var fg = GetForegroundWindow();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pidMap.TryGetValue(pid, out var procName)) return true;
            var visible = IsWindowVisible(h);
            if (!includeHidden && !visible) return true;

            GetWindowRect(h, out var rect);
            var owner = GetWindow(h, GW_OWNER);
            windows.Add(new
            {
                hwnd = FormatHwnd(h),
                pid,
                processName = procName,
                className = GetWinClass(h),
                title = GetWinText(h),
                visible,
                enabled = IsWindowEnabled(h),
                isForeground = h == fg,
                ownerHwnd = owner == IntPtr.Zero ? null : FormatHwnd(owner),
                rect = RectObj(rect)
            });
            return true;
        }, IntPtr.Zero);

        return new
        {
            sessionId = Process.GetCurrentProcess().SessionId,
            foregroundHwnd = FormatHwnd(fg),
            foregroundTitle = GetWinText(fg),
            foregroundClass = GetWinClass(fg),
            processes = procs,
            windows
        };
    }

    private IntPtr ResolveTargetWindow(string? hwndHex)
    {
        var h = ParseHwnd(hwndHex);
        if (h != IntPtr.Zero) return h;

        // Default: active EBPro top-level visible window (prefer modal dialog / main window)
        var ebProcs = Process.GetProcessesByName("EasyBuilder Pro");
        if (ebProcs.Length == 0)
            throw new InvalidOperationException("EasyBuilder Pro.exe is not running.");

        var pids = new HashSet<uint>(ebProcs.Select(p => (uint)p.Id));
        IntPtr mainCandidate = IntPtr.Zero;
        EnumWindows((w, _) =>
        {
            GetWindowThreadProcessId(w, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(w)) return true;
            GetWindowRect(w, out var r);
            if ((r.Right - r.Left) < 50 || (r.Bottom - r.Top) < 30) return true;
            if (mainCandidate == IntPtr.Zero) mainCandidate = w;
            return true;
        }, IntPtr.Zero);

        if (mainCandidate != IntPtr.Zero) return mainCandidate;
        return ebProcs[0].MainWindowHandle;
    }

    public object DumpUiTree(string? hwndHex = null, int maxDepth = 5, int maxNodes = 400, bool includeWin32Children = true, string? filter = null, bool skipUia = false)
    {
        var hwnd = ResolveTargetWindow(hwndHex);
        if (hwnd == IntPtr.Zero)
            throw new InvalidOperationException("Target window handle not found.");

        GetWindowRect(hwnd, out var winRect);
        var uiaNodes = new List<object>();
        var uiaError = (string?)null;

        if (!skipUia)
        {
            try
            {
                RunOnMta(() =>
                {
                    var root = AutomationElement.FromHandle(hwnd);
                    int visited = 0;
                    WalkDump(root, 0, maxDepth, ref visited, maxNodes, filter, uiaNodes);
                    return true;
                }, timeoutMs: 6000);
            }
            catch (Exception ex)
            {
                uiaError = ex.Message;
            }
        }

        var win32Children = new List<object>();
        if (includeWin32Children)
        {
            int count = 0;
            EnumChildWindows(hwnd, (child, _) =>
            {
                if (count >= maxNodes) return false;
                var vis = IsWindowVisible(child);
                var cls = GetWinClass(child);
                var txt = GetWinText(child);
                var ctrlId = GetDlgCtrlID(child);
                if (!string.IsNullOrEmpty(filter))
                {
                    var match = cls.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || txt.Contains(filter, StringComparison.OrdinalIgnoreCase)
                        || ctrlId.ToString().Contains(filter, StringComparison.OrdinalIgnoreCase);
                    if (!match) return true;
                }
                GetWindowRect(child, out var r);
                if (vis || !string.IsNullOrEmpty(txt))
                {
                    count++;
                    win32Children.Add(new
                    {
                        hwnd = FormatHwnd(child),
                        ctrlId,
                        className = cls,
                        text = txt.Length > 120 ? txt[..120] + "..." : txt,
                        visible = vis,
                        enabled = IsWindowEnabled(child),
                        rect = RectObj(r)
                    });
                }
                return true;
            }, IntPtr.Zero);
        }

        return new
        {
            target = new
            {
                hwnd = FormatHwnd(hwnd),
                className = GetWinClass(hwnd),
                title = GetWinText(hwnd),
                rect = RectObj(winRect)
            },
            uiaError,
            uiaCount = uiaNodes.Count,
            uiaNodes,
            win32Count = win32Children.Count,
            win32Children
        };
    }

    private static void WalkDump(AutomationElement elem, int depth, int maxDepth, ref int visited, int maxNodes, string? filter, List<object> output)
    {
        if (depth > maxDepth || visited >= maxNodes) return;
        visited++;

        var name = Safe(() => elem.Current.Name) ?? "";
        var autoId = Safe(() => elem.Current.AutomationId) ?? "";
        var cls = Safe(() => elem.Current.ClassName) ?? "";
        var ctrl = Safe(() => elem.Current.ControlType.ProgrammaticName) ?? "";
        var nativeHwnd = Safe(() => elem.Current.NativeWindowHandle);
        var rect = Safe(() => elem.Current.BoundingRectangle);

        bool include = string.IsNullOrEmpty(filter)
            || name.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || autoId.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || cls.Contains(filter, StringComparison.OrdinalIgnoreCase)
            || ctrl.Contains(filter, StringComparison.OrdinalIgnoreCase);

        if (include)
        {
            output.Add(new
            {
                depth,
                controlType = ctrl.Replace("ControlType.", ""),
                name = name.Length > 100 ? name[..100] + "..." : name,
                automationId = autoId,
                className = cls,
                hwnd = nativeHwnd != 0 ? $"0x{nativeHwnd:X}" : null,
                rect = rect.IsEmpty ? null : new
                {
                    x = (int)rect.X,
                    y = (int)rect.Y,
                    w = (int)rect.Width,
                    h = (int)rect.Height
                }
            });
        }

        if (depth == maxDepth) return;

        var child = Safe(() => Walker.GetFirstChild(elem));
        while (child is not null && visited < maxNodes)
        {
            WalkDump(child, depth + 1, maxDepth, ref visited, maxNodes, filter, output);
            child = Safe(() => Walker.GetNextSibling(child));
        }
    }

    public object InspectClipboard(string? saveRawDir = null, int previewBytes = 128)
    {
        return RunOnSta(() =>
        {
            if (!OpenClipboard(IntPtr.Zero))
                throw new InvalidOperationException("Failed to open Windows clipboard.");

            try
            {
                var formats = new List<object>();
                uint fmt = 0;
                if (!string.IsNullOrWhiteSpace(saveRawDir))
                    Directory.CreateDirectory(saveRawDir);

                while ((fmt = EnumClipboardFormats(fmt)) != 0)
                {
                    string name = GetStdFormatName(fmt);
                    if (string.IsNullOrEmpty(name))
                    {
                        var sb = new StringBuilder(256);
                        if (GetClipboardFormatName(fmt, sb, sb.Capacity) > 0)
                            name = sb.ToString();
                        else
                            name = $"Format_{fmt}";
                    }

                    long size = -1;
                    string? hexPreview = null;
                    string? asciiPreview = null;
                    string? utf16Preview = null;
                    string? savedFile = null;
                    string? readError = null;

                    try
                    {
                        var hData = GetClipboardData(fmt);
                        if (hData != IntPtr.Zero)
                        {
                            var sz = (long)GlobalSize(hData);
                            size = sz;
                            if (sz > 0 && sz <= 50 * 1024 * 1024)
                            {
                                var ptr = GlobalLock(hData);
                                if (ptr != IntPtr.Zero)
                                {
                                    try
                                    {
                                        var bytes = new byte[sz];
                                        Marshal.Copy(ptr, bytes, 0, (int)sz);

                                        int take = Math.Min((int)sz, previewBytes);
                                        hexPreview = BitConverter.ToString(bytes, 0, take).Replace("-", " ");
                                        asciiPreview = new string(bytes.Take(take).Select(b => b >= 32 && b <= 126 ? (char)b : '.').ToArray());

                                        if (fmt == 13 /* CF_UNICODETEXT */ || take >= 4)
                                        {
                                            var s16 = Encoding.Unicode.GetString(bytes, 0, take - (take % 2));
                                            utf16Preview = new string(s16.Select(c => char.IsControl(c) ? '.' : c).ToArray());
                                        }

                                        if (!string.IsNullOrWhiteSpace(saveRawDir))
                                        {
                                            var safeName = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
                                            var outFile = Path.Combine(saveRawDir, $"clip_{fmt}_{safeName}.bin");
                                            File.WriteAllBytes(outFile, bytes);
                                            savedFile = outFile;
                                        }
                                    }
                                    finally
                                    {
                                        GlobalUnlock(hData);
                                    }
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        readError = ex.Message;
                    }

                    formats.Add(new
                    {
                        formatId = fmt,
                        formatName = name,
                        sizeBytes = size,
                        hexPreview,
                        asciiPreview,
                        utf16Preview,
                        savedFile,
                        readError
                    });
                }

                return new
                {
                    formatCount = formats.Count,
                    formats
                };
            }
            finally
            {
                CloseClipboard();
            }
        });
    }

    public object WriteClipboardRawFormat(string formatName, string filePath)
    {
        if (!File.Exists(filePath))
            throw new FileNotFoundException("Raw clipboard payload file not found.", filePath);

        var bytes = File.ReadAllBytes(filePath);
        return RunOnSta(() =>
        {
            uint fmt = RegisterClipboardFormat(formatName);
            if (fmt == 0)
                throw new InvalidOperationException($"RegisterClipboardFormat failed for '{formatName}'.");

            if (!OpenClipboard(IntPtr.Zero))
                throw new InvalidOperationException("Failed to open Windows clipboard.");

            try
            {
                EmptyClipboard();
                var hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (hMem == IntPtr.Zero)
                    throw new OutOfMemoryException("GlobalAlloc failed.");

                var ptr = GlobalLock(hMem);
                if (ptr == IntPtr.Zero)
                    throw new InvalidOperationException("GlobalLock failed.");

                try
                {
                    Marshal.Copy(bytes, 0, ptr, bytes.Length);
                }
                finally
                {
                    GlobalUnlock(hMem);
                }

                var res = SetClipboardData(fmt, hMem);
                if (res == IntPtr.Zero)
                    throw new InvalidOperationException("SetClipboardData failed.");

                return new
                {
                    success = true,
                    formatId = fmt,
                    formatName,
                    bytesWritten = bytes.Length,
                    sourceFile = filePath
                };
            }
            finally
            {
                CloseClipboard();
            }
        });
    }

    private static string GetStdFormatName(uint fmt) => fmt switch
    {
        1 => "CF_TEXT",
        2 => "CF_BITMAP",
        3 => "CF_METAFILEPICT",
        7 => "CF_OEMTEXT",
        8 => "CF_DIB",
        13 => "CF_UNICODETEXT",
        14 => "CF_ENHMETAFILE",
        15 => "CF_HDROP",
        16 => "CF_LOCALE",
        17 => "CF_DIBV5",
        _ => ""
    };

    public object TakeScreenshot(string? hwndHex = null, string? outputPath = null, bool fullScreen = false)
    {
        Directory.CreateDirectory(DefaultProbeOutDir);
        var path = string.IsNullOrWhiteSpace(outputPath)
            ? Path.Combine(DefaultProbeOutDir, $"eb_screen_{DateTime.Now:yyyyMMdd_HHmmss}.png")
            : Path.GetFullPath(outputPath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        if (fullScreen)
        {
            var bounds = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            using var bmp = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
            using var g = Graphics.FromImage(bmp);
            g.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
            bmp.Save(path, ImageFormat.Png);
            return new { success = true, path, width = bounds.Width, height = bounds.Height, mode = "fullScreen" };
        }

        var hwnd = ResolveTargetWindow(hwndHex);
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        GetWindowRect(hwnd, out var r);
        int w = Math.Max(1, r.Right - r.Left);
        int h = Math.Max(1, r.Bottom - r.Top);

        using var wb = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        bool usedPrintWindow = false;
        using (var g = Graphics.FromImage(wb))
        {
            var hdc = g.GetHdc();
            try { usedPrintWindow = PrintWindow(hwnd, hdc, PW_RENDERFULLCONTENT); }
            finally { g.ReleaseHdc(hdc); }
        }

        if (!usedPrintWindow)
        {
            SetForegroundWindow(hwnd);
            Thread.Sleep(200);
            using var g = Graphics.FromImage(wb);
            g.CopyFromScreen(r.Left, r.Top, 0, 0, new Size(w, h));
        }

        wb.Save(path, ImageFormat.Png);
        return new
        {
            success = true,
            path,
            hwnd = FormatHwnd(hwnd),
            title = GetWinText(hwnd),
            width = w,
            height = h,
            rect = RectObj(r),
            mode = usedPrintWindow ? "PrintWindow" : "CopyFromScreen"
        };
    }

    public object UiAction(
        string action,
        string? hwndHex = null,
        int? x = null,
        int? y = null,
        string? text = null,
        string? uiaName = null,
        int? commandId = null,
        string? exePath = null,
        string? arguments = null,
        int waitMs = 300)
    {
        switch (action.ToLowerInvariant())
        {
            case "launch_ebpro":
            {
                var exe = string.IsNullOrWhiteSpace(exePath) ? DefaultEbProExe : exePath;
                var psi = new ProcessStartInfo
                {
                    FileName = exe,
                    Arguments = arguments ?? "",
                    WorkingDirectory = Path.GetDirectoryName(exe) ?? "",
                    UseShellExecute = true
                };
                var p = Process.Start(psi);
                Thread.Sleep(Math.Max(waitMs, 1000));
                return new { success = true, action, pid = p?.Id, exe, arguments };
            }

            case "launch_simulator":
            {
                if (string.IsNullOrWhiteSpace(arguments))
                    throw new ArgumentException("arguments must specify the .exob file path.");
                var psi = new ProcessStartInfo
                {
                    FileName = DefaultGuiE30Exe,
                    Arguments = $"-offline -f \"{arguments}\"",
                    WorkingDirectory = Path.GetDirectoryName(DefaultGuiE30Exe) ?? "",
                    UseShellExecute = false
                };
                var p = Process.Start(psi);
                Thread.Sleep(Math.Max(waitMs, 1000));
                return new { success = true, action, pid = p?.Id, exob = arguments };
            }

            case "focus":
            {
                var h = ResolveTargetWindow(hwndHex);
                if (IsIconic(h)) ShowWindow(h, SW_RESTORE);
                SetForegroundWindow(h);
                Thread.Sleep(waitMs);
                return new { success = true, action, hwnd = FormatHwnd(h), title = GetWinText(h) };
            }

            case "click":
            case "double_click":
            case "right_click":
            {
                if (x is null || y is null) throw new ArgumentException("x and y are required.");
                if (!string.IsNullOrWhiteSpace(hwndHex))
                {
                    var h = ParseHwnd(hwndHex);
                    if (h != IntPtr.Zero) SetForegroundWindow(h);
                    Thread.Sleep(100);
                }
                SetCursorPos(x.Value, y.Value);
                Thread.Sleep(50);
                if (action.Equals("right_click", StringComparison.OrdinalIgnoreCase))
                {
                    mouse_event(MOUSEEVENTF_RIGHTDOWN, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(30);
                    mouse_event(MOUSEEVENTF_RIGHTUP, 0, 0, 0, UIntPtr.Zero);
                }
                else
                {
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(30);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    if (action.Equals("double_click", StringComparison.OrdinalIgnoreCase))
                    {
                        Thread.Sleep(60);
                        mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                        Thread.Sleep(30);
                        mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    }
                }
                Thread.Sleep(waitMs);
                return new { success = true, action, x, y };
            }

            case "send_keys":
            {
                if (string.IsNullOrEmpty(text)) throw new ArgumentException("text (SendKeys pattern) is required.");
                if (!string.IsNullOrWhiteSpace(hwndHex))
                {
                    var h = ParseHwnd(hwndHex);
                    if (h != IntPtr.Zero) { SetForegroundWindow(h); Thread.Sleep(120); }
                }
                SendKeys.SendWait(text);
                Thread.Sleep(waitMs);
                return new { success = true, action, text };
            }

            case "click_uia":
            {
                if (string.IsNullOrWhiteSpace(uiaName)) throw new ArgumentException("uiaName is required.");
                return RunOnMta(() =>
                {
                    var h = ResolveTargetWindow(hwndHex);
                    SetForegroundWindow(h);
                    Thread.Sleep(100);
                    var root = AutomationElement.FromHandle(h);
                    var found = FindByName(root, uiaName, 10, 2000);
                    if (found is null)
                        return (object)new { success = false, action, error = $"UIA element '{uiaName}' not found." };
                    var r = found.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width <= 0 || r.Height <= 0)
                        return new { success = false, action, error = $"UIA element '{uiaName}' has empty bounding rect." };
                    int cx = (int)(r.X + r.Width / 2);
                    int cy = (int)(r.Y + r.Height / 2);
                    SetCursorPos(cx, cy);
                    Thread.Sleep(50);
                    mouse_event(MOUSEEVENTF_LEFTDOWN, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(30);
                    mouse_event(MOUSEEVENTF_LEFTUP, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(waitMs);
                    return new { success = true, action, uiaName, clickedX = cx, clickedY = cy };
                });
            }

            case "win32_set_text":
            {
                var h = ParseHwnd(hwndHex);
                if (h == IntPtr.Zero) throw new ArgumentException("Valid hwndHex is required.");
                SendMessage(h, WM_SETTEXT, IntPtr.Zero, text ?? "");
                Thread.Sleep(waitMs);
                return new { success = true, action, hwnd = FormatHwnd(h), text };
            }

            case "win32_click":
            {
                var h = ParseHwnd(hwndHex);
                if (h == IntPtr.Zero) throw new ArgumentException("Valid hwndHex is required.");
                PostMessage(h, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(waitMs);
                return new { success = true, action, hwnd = FormatHwnd(h) };
            }

            case "win32_command":
            {
                var h = ResolveTargetWindow(hwndHex);
                if (commandId is null) throw new ArgumentException("commandId is required.");
                PostMessage(h, WM_COMMAND, new IntPtr(commandId.Value), IntPtr.Zero);
                Thread.Sleep(waitMs);
                return new { success = true, action, hwnd = FormatHwnd(h), commandId };
            }

            case "close_window":
            {
                var h = ParseHwnd(hwndHex);
                if (h == IntPtr.Zero) throw new ArgumentException("Valid hwndHex is required.");
                PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                Thread.Sleep(waitMs);
                return new { success = true, action, hwnd = FormatHwnd(h) };
            }

            default:
                throw new ArgumentException($"Unknown ui action: {action}");
        }
    }

    public IntPtr FindEbMainWindow()
    {
        var ebProcs = Process.GetProcessesByName("EasyBuilder Pro");
        if (ebProcs.Length == 0)
            throw new InvalidOperationException("EasyBuilder Pro.exe is not running.");

        var pids = new HashSet<uint>(ebProcs.Select(p => (uint)p.Id));
        IntPtr found = IntPtr.Zero;
        EnumWindows((w, _) =>
        {
            GetWindowThreadProcessId(w, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(w)) return true;
            if (GetWinClass(w).Equals("EasyBuilderPro", StringComparison.OrdinalIgnoreCase))
            {
                found = w;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found != IntPtr.Zero ? found : ebProcs[0].MainWindowHandle;
    }

    public IntPtr WaitForEbDialog(Func<string, string, bool> predicate, int timeoutMs = 5000)
    {
        var ebProcs = Process.GetProcessesByName("EasyBuilder Pro");
        if (ebProcs.Length == 0) return IntPtr.Zero;
        var pids = new HashSet<uint>(ebProcs.Select(p => (uint)p.Id));

        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            IntPtr match = IntPtr.Zero;
            EnumWindows((w, _) =>
            {
                GetWindowThreadProcessId(w, out var pid);
                if (!pids.Contains(pid) || !IsWindowVisible(w)) return true;
                var cls = GetWinClass(w);
                var title = GetWinText(w);
                if (predicate(title, cls))
                {
                    match = w;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (match != IntPtr.Zero) return match;
            Thread.Sleep(150);
        }
        return IntPtr.Zero;
    }

    public IntPtr FindChildByCtrlId(IntPtr parentHwnd, int ctrlId, string? className = null)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(parentHwnd, (c, _) =>
        {
            if (GetDlgCtrlID(c) == ctrlId)
            {
                if (string.IsNullOrEmpty(className) || GetWinClass(c).Equals(className, StringComparison.OrdinalIgnoreCase))
                {
                    found = c;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public string ReadWindowText(IntPtr hwnd) => GetWinText(hwnd);

    private IntPtr _cachedStatusBarHwnd = IntPtr.Zero;
    private string _cachedStatusBarModel = "";

    public string ReadStatusBarModel(IntPtr mainHwnd)
    {
        if (mainHwnd == _cachedStatusBarHwnd && !string.IsNullOrEmpty(_cachedStatusBarModel))
            return _cachedStatusBarModel;

        var res = RunOnMta(() =>
        {
            IntPtr sbQt = IntPtr.Zero;
            EnumChildWindows(mainHwnd, (c, _) =>
            {
                if (GetWinClass(c).StartsWith("EBRibbonStatusBar", StringComparison.OrdinalIgnoreCase))
                {
                    sbQt = c;
                    return false;
                }
                return true;
            }, IntPtr.Zero);
            if (sbQt == IntPtr.Zero) return "";
            var root = AutomationElement.FromHandle(sbQt);
            var texts = new List<string>();
            int visited = 0;
            CollectTextNames(root, 0, 6, ref visited, 80, texts);
            return texts.FirstOrDefault(t => t.Contains(" x ") || t.Contains("MT") || t.Contains("TK") || t.Contains("cMT")) ?? string.Join(" | ", texts.Take(4));
        });
        if (!string.IsNullOrEmpty(res))
        {
            _cachedStatusBarHwnd = mainHwnd;
            _cachedStatusBarModel = res;
        }
        return res;
    }

    public List<string> ReadAllUiaText(IntPtr hwnd, int maxDepth = 6, int maxNodes = 250)
    {
        return RunOnMta(() =>
        {
            var root = AutomationElement.FromHandle(hwnd);
            var list = new List<string>();
            int visited = 0;
            CollectTextNames(root, 0, maxDepth, ref visited, maxNodes, list);
            return list;
        });
    }

    private static void CollectTextNames(AutomationElement elem, int depth, int maxDepth, ref int visited, int maxNodes, List<string> acc)
    {
        if (depth > maxDepth || visited >= maxNodes) return;
        visited++;
        var name = Safe(() => elem.Current.Name) ?? "";
        if (!string.IsNullOrWhiteSpace(name)) acc.Add(name.Trim());
        if (depth == maxDepth) return;
        var child = Safe(() => Walker.GetFirstChild(elem));
        while (child is not null && visited < maxNodes)
        {
            CollectTextNames(child, depth + 1, maxDepth, ref visited, maxNodes, acc);
            child = Safe(() => Walker.GetNextSibling(child));
        }
    }

    public byte[]? ReadClipboardRawBytes(string formatName)
    {
        return RunOnSta(() =>
        {
            uint fmt = RegisterClipboardFormat(formatName);
            if (fmt == 0 || !OpenClipboard(IntPtr.Zero)) return null;
            try
            {
                var hData = GetClipboardData(fmt);
                if (hData == IntPtr.Zero) return null;
                var sz = (int)GlobalSize(hData);
                if (sz <= 0) return null;
                var ptr = GlobalLock(hData);
                if (ptr == IntPtr.Zero) return null;
                try
                {
                    var bytes = new byte[sz];
                    Marshal.Copy(ptr, bytes, 0, sz);
                    return bytes;
                }
                finally { GlobalUnlock(hData); }
            }
            finally { CloseClipboard(); }
        });
    }

    public void WriteClipboardRawBytes(string formatName, byte[] bytes)
    {
        RunOnSta(() =>
        {
            uint fmt = RegisterClipboardFormat(formatName);
            if (fmt == 0) throw new InvalidOperationException($"RegisterClipboardFormat failed for '{formatName}'.");
            if (!OpenClipboard(IntPtr.Zero)) throw new InvalidOperationException("Failed to open Windows clipboard.");
            try
            {
                EmptyClipboard();
                var hMem = GlobalAlloc(GMEM_MOVEABLE, (UIntPtr)bytes.Length);
                if (hMem == IntPtr.Zero) throw new OutOfMemoryException("GlobalAlloc failed.");
                var ptr = GlobalLock(hMem);
                if (ptr == IntPtr.Zero) throw new InvalidOperationException("GlobalLock failed.");
                try { Marshal.Copy(bytes, 0, ptr, bytes.Length); }
                finally { GlobalUnlock(hMem); }
                if (SetClipboardData(fmt, hMem) == IntPtr.Zero)
                    throw new InvalidOperationException("SetClipboardData failed.");
                return true;
            }
            finally { CloseClipboard(); }
        });
    }

    public bool SubmitFileDialog(IntPtr fileDlgHwnd, string filePath)
    {
        var edit = FindChildByCtrlId(fileDlgHwnd, 1148, "Edit");
        if (edit == IntPtr.Zero) edit = FindChildByCtrlId(fileDlgHwnd, 1001, "Edit");
        var okBtn = FindChildByCtrlId(fileDlgHwnd, 1, "Button");
        if (edit == IntPtr.Zero || okBtn == IntPtr.Zero) return false;
        SendMessage(edit, WM_SETTEXT, IntPtr.Zero, filePath);
        Thread.Sleep(150);
        PostMessage(okBtn, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
        Thread.Sleep(400);
        return true;
    }

    public object ProbeCommands(int[] cmdIds, int waitMs = 350)
    {
        var mainHwnd = FindEbMainWindow();
        var results = new List<object>();

        foreach (var cmd in cmdIds)
        {
            var before = new HashSet<IntPtr>(SnapshotEbDialogHwnds().Select(x => x.hwnd));
            PostWin32Command(mainHwnd, cmd);
            Thread.Sleep(waitMs);

            var after = SnapshotEbDialogHwnds();
            var newDlgs = after.Where(x => !before.Contains(x.hwnd)).ToList();
            var opened = new List<object>();
            foreach (var d in newDlgs)
            {
                opened.Add(new { hwnd = FormatHwnd(d.hwnd), className = d.cls, title = d.title });
                PostWin32Close(d.hwnd);
            }
            if (newDlgs.Count > 0) Thread.Sleep(250);

            results.Add(new
            {
                cmdId = cmd,
                hex = $"0x{cmd:X4}",
                mainTitleAfter = GetWinText(mainHwnd),
                openedDialogs = opened
            });
        }
        return new { count = results.Count, results };
    }

    private List<(IntPtr hwnd, string cls, string title)> SnapshotEbDialogHwnds()
    {
        var list = new List<(IntPtr, string, string)>();
        var pids = new HashSet<uint>(Process.GetProcessesByName("EasyBuilder Pro").Select(p => (uint)p.Id));
        EnumWindows((w, _) =>
        {
            GetWindowThreadProcessId(w, out var pid);
            if (!pids.Contains(pid) || !IsWindowVisible(w)) return true;
            var cls = GetWinClass(w);
            if (cls == "EasyBuilderPro" || cls == "Qt5QWindowToolSaveBitsOwnDC") return true;
            list.Add((w, cls, GetWinText(w)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public void PostWin32Command(IntPtr hwnd, int cmdId) => PostMessage(hwnd, WM_COMMAND, new IntPtr(cmdId), IntPtr.Zero);
    public void PostWin32Click(IntPtr hwnd) => PostMessage(hwnd, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
    public void PostWin32Close(IntPtr hwnd) => PostMessage(hwnd, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    public void SetWin32Text(IntPtr hwnd, string text) => SendMessage(hwnd, WM_SETTEXT, IntPtr.Zero, text);

    public IntPtr FindMdiClient(IntPtr mainHwnd)
    {
        IntPtr found = IntPtr.Zero;
        EnumChildWindows(mainHwnd, (c, _) =>
        {
            if (GetWinClass(c).Equals("MDIClient", StringComparison.OrdinalIgnoreCase))
            {
                found = c;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public List<(IntPtr hwnd, int? windowId, string title)> ListOpenMdiWindows(IntPtr mainHwnd)
    {
        var result = new List<(IntPtr, int?, string)>();
        var mdi = FindMdiClient(mainHwnd);
        if (mdi == IntPtr.Zero) return result;

        var seen = new HashSet<IntPtr>();
        EnumChildWindows(mdi, (c, _) =>
        {
            if (!seen.Add(c)) return true;
            var txt = GetWinText(c).Trim();
            if (string.IsNullOrEmpty(txt)) return true;
            var cls = GetWinClass(c);
            if (!cls.StartsWith("Afx:", StringComparison.OrdinalIgnoreCase)) return true;

            int? wid = null;
            var dash = txt.IndexOf('-');
            if (dash > 0 && int.TryParse(txt[..dash].Trim(), out var parsed))
                wid = parsed;
            if (wid.HasValue)
                result.Add((c, wid, txt));
            return true;
        }, IntPtr.Zero);
        return result;
    }

    public bool ActivateOpenMdiWindow(IntPtr mainHwnd, int windowId)
    {
        var mdi = FindMdiClient(mainHwnd);
        if (mdi == IntPtr.Zero) return false;
        var open = ListOpenMdiWindows(mainHwnd);
        var match = open.FirstOrDefault(w => w.windowId == windowId);
        if (match.hwnd == IntPtr.Zero) return false;
        SendMessage(mdi, WM_MDIACTIVATE, match.hwnd, IntPtr.Zero);
        Thread.Sleep(200);
        return true;
    }

    public List<(int index, int? windowId, string size, string name, long itemData, string text, bool isOpen)> ReadWindowListBox(IntPtr lbHwnd)
    {
        var items = new List<(int, int?, string, string, long, string, bool)>();
        int count = (int)SendMessage(lbHwnd, LB_GETCOUNT, IntPtr.Zero, IntPtr.Zero);
        if (count <= 0 || count > 4096) return items;

        for (int i = 0; i < count; i++)
        {
            long data = SendMessage(lbHwnd, LB_GETITEMDATA, new IntPtr(i), IntPtr.Zero).ToInt64();
            int len = (int)SendMessage(lbHwnd, LB_GETTEXTLEN, new IntPtr(i), IntPtr.Zero);
            string text = "";
            if (len > 0 && len < 2048)
            {
                var sb = new StringBuilder(len + 4);
                SendMessage(lbHwnd, LB_GETTEXT, new IntPtr(i), sb);
                text = sb.ToString();
            }

            // Verified EBPro Window List format: " *\t10\t1024 x 600\tWINDOW_010" or "  \t11\t1024 x 600\t配方选择"
            var parts = text.Split('\t');
            bool isOpen = parts.Length > 0 && parts[0].Contains('*');
            int? wid = null;
            string size = parts.Length > 2 ? parts[2].Trim() : "";
            string name = parts.Length > 3 ? parts[3].Trim() : "";

            if (parts.Length > 1 && int.TryParse(parts[1].Trim(), out var parsedTabId))
            {
                wid = parsedTabId;
            }
            else if (data > 0 && data < 2000)
            {
                wid = (int)data;
            }
            else
            {
                var trimmed = text.TrimStart(' ', '*', '\t');
                int sp = 0;
                while (sp < trimmed.Length && char.IsDigit(trimmed[sp])) sp++;
                if (sp > 0 && int.TryParse(trimmed[..sp], out var parsed)) wid = parsed;
            }
            items.Add((i, wid, size, name, data, text, isOpen));
        }
        return items;
    }

    public void SelectWin32ListBoxIndex(IntPtr dlgHwnd, IntPtr lbHwnd, int ctrlId, int index)
    {
        SendMessage(lbHwnd, LB_SETCURSEL, new IntPtr(index), IntPtr.Zero);
        var wParam = new IntPtr((LBN_SELCHANGE << 16) | (ctrlId & 0xFFFF));
        SendMessage(dlgHwnd, WM_COMMAND, wParam, lbHwnd);
        Thread.Sleep(120);
    }

    public bool SelectWin32ComboBoxByPrefix(IntPtr dlgHwnd, IntPtr cbHwnd, int ctrlId, string prefix)
    {
        const uint CB_GETCOUNT = 0x0146;
        const uint CB_GETLBTEXT = 0x0148;
        const uint CB_GETLBTEXTLEN = 0x0149;
        const uint CB_SETCURSEL = 0x014E;
        const int CBN_SELCHANGE = 1;

        int count = SendMessage(cbHwnd, CB_GETCOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32();
        int matchIdx = -1;
        for (int i = 0; i < count; i++)
        {
            int len = SendMessage(cbHwnd, CB_GETLBTEXTLEN, new IntPtr(i), IntPtr.Zero).ToInt32();
            if (len < 0) continue;
            var sb = new StringBuilder(len + 4);
            SendMessage(cbHwnd, CB_GETLBTEXT, new IntPtr(i), sb);
            var txt = sb.ToString().Trim();
            if (txt.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || txt.Equals(prefix, StringComparison.OrdinalIgnoreCase))
            {
                matchIdx = i;
                break;
            }
        }
        if (matchIdx < 0) return false;
        SendMessage(cbHwnd, CB_SETCURSEL, new IntPtr(matchIdx), IntPtr.Zero);
        var wParam = new IntPtr((CBN_SELCHANGE << 16) | (ctrlId & 0xFFFF));
        SendMessage(dlgHwnd, WM_COMMAND, wParam, cbHwnd);
        Thread.Sleep(80);
        return true;
    }

    public void SetWin32CheckBox(IntPtr dlgHwnd, IntPtr btnHwnd, int ctrlId, bool check)
    {
        const uint BM_GETCHECK = 0x00F0;
        const uint BM_CLICK = 0x00F5;
        bool cur = SendMessage(btnHwnd, BM_GETCHECK, IntPtr.Zero, IntPtr.Zero).ToInt32() != 0;
        if (cur != check)
        {
            SendMessage(btnHwnd, BM_CLICK, IntPtr.Zero, IntPtr.Zero);
            Thread.Sleep(80);
        }
    }

    private static AutomationElement? FindByName(AutomationElement elem, string target, int maxDepth, int maxNodes)
    {
        int visited = 0;
        return FindCore(elem, target, 0, maxDepth, ref visited, maxNodes);
    }

    private static AutomationElement? FindCore(AutomationElement elem, string target, int depth, int maxDepth, ref int visited, int maxNodes)
    {
        if (depth > maxDepth || visited >= maxNodes) return null;
        visited++;

        var name = Safe(() => elem.Current.Name) ?? "";
        var autoId = Safe(() => elem.Current.AutomationId) ?? "";
        if (depth > 0 && (name.Equals(target, StringComparison.OrdinalIgnoreCase)
            || autoId.Equals(target, StringComparison.OrdinalIgnoreCase)
            || name.Contains(target, StringComparison.OrdinalIgnoreCase)))
            return elem;

        if (depth == maxDepth) return null;
        var child = Safe(() => Walker.GetFirstChild(elem));
        while (child is not null && visited < maxNodes)
        {
            var found = FindCore(child, target, depth + 1, maxDepth, ref visited, maxNodes);
            if (found is not null) return found;
            child = Safe(() => Walker.GetNextSibling(child));
        }
        return null;
    }
}
