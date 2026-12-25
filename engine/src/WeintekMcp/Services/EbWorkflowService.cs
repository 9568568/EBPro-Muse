using System.Diagnostics;
using System.IO;
using System.Text.RegularExpressions;
using WeintekMcp.Models;

namespace WeintekMcp.Services;

/// <summary>
/// High-level closed-loop workflows for EasyBuilder Pro automation:
/// project inspection, clipboard template capture & batch page pasting,
/// KV-X tag / alarm / label import, auto-compile log capture, and offline simulation.
/// </summary>
public sealed class EbWorkflowService
{
    public const int CMD_SAVE = 57603;
    public const int CMD_COPY = 57634;
    public const int CMD_PASTE = 57637;
    public const int CMD_WINDOW_LIST = 57648;
    public const int CMD_SELECT_ALL = 26220;
    public const int CMD_PROPERTIES = 26222;
    public const int CMD_DELETE = 26223;
    public const int CMD_MACRO = 33121;
    public const int CMD_CLOSE_WIN = 33182;
    public const int CMD_COMPILE = 33365;
    public const int CMD_ADDRESS_TAG_LIB = 33450;
    public const int CMD_SIM_ONLINE = 25201;
    public const int CMD_DOWNLOAD = 25202;
    public const int CMD_SIM_OFFLINE = 25203;

    private readonly EbProbeDriver _driver;
    private readonly EbClipboardEngine _clip;

    public EbWorkflowService(EbProbeDriver driver, EbClipboardEngine clip)
    {
        _driver = driver;
        _clip = clip;
    }

    public object GetProjectInfo()
    {
        var mainHwnd = _driver.FindEbMainWindow();
        var title = _driver.ReadWindowText(mainHwnd);
        var modelLine = _driver.ReadStatusBarModel(mainHwnd);

        // Parse title: "EasyBuilder Pro V6.10.02.421s : phase0_demo.emtp - [10 - WINDOW_010 ]"
        string version = "", projectName = "", windowInfo = "";
        int? windowId = null;
        var m = Regex.Match(title, @"EasyBuilder Pro\s+([^:]+):\s*(.+?)\s*-\s*\[(.+?)\]");
        if (m.Success)
        {
            version = m.Groups[1].Value.Trim();
            projectName = m.Groups[2].Value.Trim();
            windowInfo = m.Groups[3].Value.Trim();
            var wm = Regex.Match(windowInfo, @"^(\d+)");
            if (wm.Success && int.TryParse(wm.Groups[1].Value, out var wid)) windowId = wid;
        }

        var templates = Directory.Exists(_clip.TemplatesDir)
            ? Directory.GetFiles(_clip.TemplatesDir, "*.bin").Select(Path.GetFileNameWithoutExtension).ToArray()
            : Array.Empty<string>();

        var openWindows = _driver.ListOpenMdiWindows(mainHwnd)
            .Select(w => new { hwnd = $"0x{w.hwnd.ToInt64():X}", windowId = w.windowId, title = w.title })
            .ToArray();

        return new
        {
            hwnd = $"0x{mainHwnd.ToInt64():X}",
            version,
            projectName,
            windowId,
            windowInfo,
            openWindows,
            hmiModel = modelLine,
            templatesDir = _clip.TemplatesDir,
            availableTemplates = templates
        };
    }

    public object CaptureTemplate(string templateName)
    {
        if (string.IsNullOrWhiteSpace(templateName))
            throw new ArgumentException("templateName is required.");

        var mainHwnd = _driver.FindEbMainWindow();
        _driver.PostWin32Command(mainHwnd, CMD_COPY);
        Thread.Sleep(350);

        var bytes = _driver.ReadClipboardRawBytes(EbClipboardEngine.ClipboardFormatName);
        if (bytes is null || bytes.Length == 0)
            throw new InvalidOperationException("No EBClipboardObject found on clipboard. Please select an object in EBPro first.");

        Directory.CreateDirectory(_clip.TemplatesDir);
        var safe = Path.GetFileNameWithoutExtension(templateName.Trim());
        var outPath = Path.Combine(_clip.TemplatesDir, safe + ".bin");
        File.WriteAllBytes(outPath, bytes);

        return new
        {
            success = true,
            templateName = safe,
            savedPath = outPath,
            summary = EbClipboardEngine.InspectBlobSummary(bytes)
        };
    }

    public object ReadWindowObjects(int? windowId = null, bool selectAll = true, string? saveJsonPath = null)
    {
        if (windowId.HasValue)
        {
            ManageWindow("switch", windowId: windowId.Value);
            // Second WM_MDIACTIVATE guarantees canvas focus on freshly opened MDI windows
            ManageWindow("switch", windowId: windowId.Value);
        }

        var mainHwnd = _driver.FindEbMainWindow();
        if (selectAll)
        {
            _driver.PostWin32Command(mainHwnd, CMD_SELECT_ALL);
            Thread.Sleep(250);
        }

        _driver.PostWin32Command(mainHwnd, CMD_COPY);
        Thread.Sleep(450);

        var bytes = _driver.ReadClipboardRawBytes(EbClipboardEngine.ClipboardFormatName);
        if (bytes is null || bytes.Length == 0)
            return new { success = false, error = "No EBClipboardObject on clipboard (window may be empty or not focused)." };

        var parsed = EbClipboardEngine.ParseClipboardBlob(bytes);
        if (!string.IsNullOrWhiteSpace(saveJsonPath))
        {
            var full = Path.GetFullPath(saveJsonPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            var json = System.Text.Json.JsonSerializer.Serialize(parsed, new System.Text.Json.JsonSerializerOptions
            {
                PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
                DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull,
                WriteIndented = true,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(full, json, System.Text.Encoding.UTF8);
        }

        return new
        {
            success = true,
            project = GetProjectInfo(),
            savedJsonPath = saveJsonPath,
            canvas = parsed
        };
    }

    public object PasteObjects(IReadOnlyList<EbObjectSpec> objects, bool clearCanvasFirst = false, string? plcDeviceName = null, string? saveBlobPath = null)
    {
        var mainHwnd = _driver.FindEbMainWindow();
        var title = _driver.ReadWindowText(mainHwnd);
        var modelLine = _driver.ReadStatusBarModel(mainHwnd);

        // Pre-paste compatibility check (cMT series & EBPro version < 6.10.02)
        string? compatWarning = null;
        if (!string.IsNullOrWhiteSpace(modelLine) && modelLine.Contains("cMT", StringComparison.OrdinalIgnoreCase))
        {
            compatWarning = $"Current project HMI model '{modelLine}' is a cMT/cMT-X series. Built-in templates/*.bin are for MT/iE/iP series and may be rejected by EBPro; capture cMT prototypes via eb_capture_template first.";
        }
        else
        {
            var vm = Regex.Match(title, @"V(\d+)\.(\d+)\.(\d+)");
            if (vm.Success
                && int.TryParse(vm.Groups[1].Value, out int maj)
                && int.TryParse(vm.Groups[2].Value, out int min)
                && int.TryParse(vm.Groups[3].Value, out int pat)
                && (maj < 6 || (maj == 6 && (min < 10 || (min == 10 && pat < 2)))))
            {
                compatWarning = $"Current EasyBuilder Pro version ({vm.Value}) is older than bundled templates (V6.10.02.421s). Older EBPro versions reject newer clipboard headers; upgrade to V6.10.02+ or re-capture local templates via eb_capture_template.";
            }
        }

        var blob = _clip.BuildClipboardBlob(objects, plcDeviceName, mainHwnd);

        if (!string.IsNullOrWhiteSpace(saveBlobPath))
        {
            var full = Path.GetFullPath(saveBlobPath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, blob);
        }

        if (clearCanvasFirst)
        {
            _driver.PostWin32Command(mainHwnd, CMD_SELECT_ALL);
            Thread.Sleep(150);
            _driver.PostWin32Command(mainHwnd, CMD_DELETE);
            Thread.Sleep(200);
        }

        _driver.WriteClipboardRawBytes(EbClipboardEngine.ClipboardFormatName, blob);
        Thread.Sleep(150);
        _driver.PostWin32Command(mainHwnd, CMD_PASTE);
        Thread.Sleep(500);

        // Detect if EBPro popped up a clipboard rejection alert (e.g. "剪贴簿内容无效或不被支持")
        var errPop = _driver.WaitForEbDialog((t, c) => c == "#32770" && t == "EasyBuilder Pro", 300);
        if (errPop != IntPtr.Zero)
        {
            string popMsg = "";
            var st = _driver.FindChildByCtrlId(errPop, 65535, "Static");
            if (st != IntPtr.Zero) popMsg = _driver.ReadWindowText(st);
            var ok = _driver.FindChildByCtrlId(errPop, 2, "Button");
            if (ok == IntPtr.Zero) ok = _driver.FindChildByCtrlId(errPop, 1, "Button");
            if (ok != IntPtr.Zero) _driver.PostWin32Click(ok);
            return new
            {
                success = false,
                pastedCount = 0,
                blobBytes = blob.Length,
                ebProError = popMsg,
                compatibilityWarning = compatWarning ?? "EBPro rejected the clipboard payload. Check that EBPro >= V6.10.02.421s and HMI model is MT/iE/iP (not cMT-X)."
            };
        }

        return new
        {
            success = true,
            pastedCount = objects.Count,
            blobBytes = blob.Length,
            clearedBeforePaste = clearCanvasFirst,
            compatibilityWarning = compatWarning
        };
    }

    public object ImportKvxTags(string? variableTxtPath, IReadOnlyList<string>? tsvFiles = null, IReadOnlyList<EbKvxTagRow>? rows = null)
    {
        string targetTxt;
        if (!string.IsNullOrWhiteSpace(variableTxtPath) && File.Exists(variableTxtPath))
        {
            targetTxt = Path.GetFullPath(variableTxtPath);
        }
        else if (tsvFiles is { Count: > 0 })
        {
            var outTxt = variableTxtPath ?? Path.Combine(EbProbeDriver.DefaultProbeOutDir, "generated_Variable.txt");
            (targetTxt, _) = EbTableGenerator.GenerateKvxVariableTxtFromTsv(tsvFiles, outTxt);
        }
        else if (rows is { Count: > 0 })
        {
            var outTxt = variableTxtPath ?? Path.Combine(EbProbeDriver.DefaultProbeOutDir, "generated_Variable.txt");
            targetTxt = EbTableGenerator.GenerateKvxVariableTxt(rows, outTxt);
        }
        else
        {
            throw new ArgumentException("Provide variableTxtPath, tsvFiles, or rows.");
        }

        var mainHwnd = _driver.FindEbMainWindow();
        // Switch to Home tab & click System Parameters icon
        var mainHex = $"0x{mainHwnd.ToInt64():X}";
        _driver.UiAction("click", mainHex, x: 195, y: 50, waitMs: 300);
        _driver.UiAction("click", mainHex, x: 150, y: 100, waitMs: 600);

        var sysDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && t.Contains("系统参数"), 4000);
        if (sysDlg == IntPtr.Zero)
            return new { success = false, error = "System Parameters dialog did not open.", variableTxt = targetTxt };

        // Click "导入标签..."
        var sysHex = $"0x{sysDlg.ToInt64():X}";
        _driver.UiAction("click_uia", sysHex, uiaName: "导入标签...", waitMs: 600);

        var openDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "打开" || t.Contains("Open")), 4000);
        if (openDlg == IntPtr.Zero)
        {
            _driver.PostWin32Close(sysDlg);
            return new { success = false, error = "File Open dialog did not open. Ensure KEYENCE KV-8000/KV-X device is selected.", variableTxt = targetTxt };
        }

        _driver.SubmitFileDialog(openDlg, targetTxt);

        // Handle "选择要导入的标签 ?" -> click "全部导入" (ctrlId=4)
        var choiceDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && t.Contains("导入标签"), 4000);
        if (choiceDlg != IntPtr.Zero)
        {
            var allBtn = _driver.FindChildByCtrlId(choiceDlg, 4, "Button");
            if (allBtn != IntPtr.Zero) _driver.PostWin32Click(allBtn);
            Thread.Sleep(800);
        }

        // Handle result messagebox ("成功导入标签资讯.")
        string resultMsg = "";
        var msgDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && t == "EasyBuilder Pro", 5000);
        if (msgDlg != IntPtr.Zero)
        {
            var txtCtrl = _driver.FindChildByCtrlId(msgDlg, 65535, "Static");
            if (txtCtrl != IntPtr.Zero) resultMsg = _driver.ReadWindowText(txtCtrl);
            var okBtn = _driver.FindChildByCtrlId(msgDlg, 2, "Button");
            if (okBtn == IntPtr.Zero) okBtn = _driver.FindChildByCtrlId(msgDlg, 1, "Button");
            if (okBtn != IntPtr.Zero) _driver.PostWin32Click(okBtn);
            Thread.Sleep(300);
        }

        // Click OK (ctrlId=1) on System Parameters
        var sysOk = _driver.FindChildByCtrlId(sysDlg, 1, "Button");
        if (sysOk != IntPtr.Zero) _driver.PostWin32Click(sysOk);
        Thread.Sleep(400);

        return new
        {
            success = resultMsg.Contains("成功") || resultMsg.Contains("success", StringComparison.OrdinalIgnoreCase),
            message = resultMsg,
            variableTxt = targetTxt
        };
    }

    public object ImportEventLog(string? xlsPath, IReadOnlyList<EbEventRow>? rows = null)
    {
        string targetXls;
        if (rows is { Count: > 0 })
        {
            var outPath = string.IsNullOrWhiteSpace(xlsPath)
                ? Path.Combine(EbProbeDriver.DefaultProbeOutDir, "eb_event_log.xls")
                : xlsPath;
            targetXls = EbTableGenerator.GenerateEventLogXls(rows, outPath);
        }
        else if (!string.IsNullOrWhiteSpace(xlsPath) && File.Exists(xlsPath))
        {
            targetXls = Path.GetFullPath(xlsPath);
        }
        else
        {
            throw new ArgumentException("Provide rows or an existing xlsPath.");
        }

        var mainHwnd = _driver.FindEbMainWindow();
        var mainHex = $"0x{mainHwnd.ToInt64():X}";
        // Data/History tab -> Event Log
        _driver.UiAction("click", mainHex, x: 375, y: 50, waitMs: 350);
        _driver.UiAction("click", mainHex, x: 224, y: 98, waitMs: 600);

        var evtDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && t.Contains("事件登录"), 4000);
        if (evtDlg == IntPtr.Zero)
            return new { success = false, error = "Event Log dialog did not open.", xlsPath = targetXls };

        // Click "导入..." (ctrlId=7)
        var importBtn = _driver.FindChildByCtrlId(evtDlg, 7, "Button");
        if (importBtn == IntPtr.Zero)
        {
            _driver.PostWin32Close(evtDlg);
            return new { success = false, error = "Import button (id=7) not found in Event Log dialog.", xlsPath = targetXls };
        }
        _driver.PostWin32Click(importBtn);
        Thread.Sleep(500);

        var openDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "打开" || t.Contains("Open")), 4000);
        if (openDlg == IntPtr.Zero)
        {
            _driver.PostWin32Close(evtDlg);
            return new { success = false, error = "File Open dialog did not open.", xlsPath = targetXls };
        }
        _driver.SubmitFileDialog(openDlg, targetXls);
        Thread.Sleep(800);

        // Dismiss any confirmation or status popups (e.g. overwrite/merge/success)
        var popupMessages = new List<string>();
        for (int i = 0; i < 4; i++)
        {
            var pop = _driver.WaitForEbDialog((t, c) => c == "#32770" && t == "EasyBuilder Pro", 700);
            if (pop == IntPtr.Zero) break;
            var msgCtrl = _driver.FindChildByCtrlId(pop, 65535, "Static");
            if (msgCtrl != IntPtr.Zero) popupMessages.Add(_driver.ReadWindowText(msgCtrl));
            // Prefer Yes (6) or OK (1/2)
            var btn = _driver.FindChildByCtrlId(pop, 6, "Button");
            if (btn == IntPtr.Zero) btn = _driver.FindChildByCtrlId(pop, 1, "Button");
            if (btn == IntPtr.Zero) btn = _driver.FindChildByCtrlId(pop, 2, "Button");
            if (btn != IntPtr.Zero) _driver.PostWin32Click(btn);
            else _driver.PostWin32Close(pop);
            Thread.Sleep(400);
        }

        // Read updated event count from Static id=1290 (e.g. "12 / 10000")
        var cntCtrl = _driver.FindChildByCtrlId(evtDlg, 1290, "Static");
        var countText = cntCtrl != IntPtr.Zero ? _driver.ReadWindowText(cntCtrl) : "";

        // Close Event Log dialog (ctrlId=2)
        var closeBtn = _driver.FindChildByCtrlId(evtDlg, 2, "Button");
        if (closeBtn != IntPtr.Zero) _driver.PostWin32Click(closeBtn);
        else _driver.PostWin32Close(evtDlg);
        Thread.Sleep(300);

        return new
        {
            success = !string.IsNullOrEmpty(countText) && !countText.StartsWith("0 /"),
            eventCountText = countText,
            popupMessages,
            xlsPath = targetXls
        };
    }

    public object ImportLabelLib(string? csvPath, IReadOnlyList<EbLabelRow>? rows = null)
    {
        string targetCsv;
        if (rows is { Count: > 0 })
        {
            var outPath = string.IsNullOrWhiteSpace(csvPath)
                ? Path.Combine(EbProbeDriver.DefaultProbeOutDir, "eb_label_lib.csv")
                : csvPath;
            targetCsv = EbTableGenerator.GenerateLabelLibCsv(rows, outPath);
        }
        else if (!string.IsNullOrWhiteSpace(csvPath) && File.Exists(csvPath))
        {
            targetCsv = Path.GetFullPath(csvPath);
        }
        else
        {
            throw new ArgumentException("Provide rows or an existing csvPath.");
        }

        var mainHwnd = _driver.FindEbMainWindow();
        var mainHex = $"0x{mainHwnd.ToInt64():X}";
        // Project tab -> Label Library
        _driver.UiAction("click", mainHex, x: 255, y: 50, waitMs: 350);
        _driver.UiAction("click", mainHex, x: 647, y: 98, waitMs: 600);

        var lblDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && t.Contains("文字库"), 4000);
        if (lblDlg == IntPtr.Zero)
            return new { success = false, error = "Label Library dialog did not open.", csvPath = targetCsv };

        // Click "导入文字库文件..." (ctrlId=1246)
        var importBtn = _driver.FindChildByCtrlId(lblDlg, 1246, "Button");
        if (importBtn == IntPtr.Zero)
        {
            _driver.PostWin32Close(lblDlg);
            return new { success = false, error = "Import CSV button (id=1246) not found.", csvPath = targetCsv };
        }
        _driver.PostWin32Click(importBtn);
        Thread.Sleep(500);

        var openDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "打开" || t.Contains("Open")), 4000);
        if (openDlg != IntPtr.Zero)
        {
            _driver.SubmitFileDialog(openDlg, targetCsv);
            Thread.Sleep(700);
        }

        // Dismiss any confirmation popup
        var pop = _driver.WaitForEbDialog((t, c) => c == "#32770" && t == "EasyBuilder Pro", 800);
        if (pop != IntPtr.Zero)
        {
            var btn = _driver.FindChildByCtrlId(pop, 6, "Button");
            if (btn == IntPtr.Zero) btn = _driver.FindChildByCtrlId(pop, 1, "Button");
            if (btn == IntPtr.Zero) btn = _driver.FindChildByCtrlId(pop, 2, "Button");
            if (btn != IntPtr.Zero) _driver.PostWin32Click(btn);
            Thread.Sleep(400);
        }

        var okBtn = _driver.FindChildByCtrlId(lblDlg, 1, "Button");
        if (okBtn != IntPtr.Zero) _driver.PostWin32Click(okBtn);
        Thread.Sleep(300);

        return new { success = true, csvPath = targetCsv };
    }

    public object CompileProject(bool saveFirst = true, bool closeDialogAfter = true, string? screenshotPath = null)
    {
        var mainHwnd = _driver.FindEbMainWindow();
        if (saveFirst)
        {
            _driver.PostWin32Command(mainHwnd, CMD_SAVE);
            Thread.Sleep(2200);
        }

        _driver.PostWin32Command(mainHwnd, CMD_COMPILE);

        var cmpDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "编译" || t.Contains("Compile")), 5000);
        if (cmpDlg == IntPtr.Zero)
            return new { passed = false, error = "Compile dialog did not appear. Make sure the project is saved to a path without '-'." };

        // Wait for compile to finish (poll up to 12s for "成功" / "错误" / button enabled)
        string emtpPath = "", exobPath = "";
        var logLines = new List<string>();
        bool finished = false;
        var sw = Stopwatch.StartNew();

        while (sw.ElapsedMilliseconds < 20000)
        {
            var p1 = _driver.FindChildByCtrlId(cmpDlg, 1224, "Static");
            var p2 = _driver.FindChildByCtrlId(cmpDlg, 1232, "Static");
            if (p1 != IntPtr.Zero) emtpPath = _driver.ReadWindowText(p1);
            if (p2 != IntPtr.Zero) exobPath = _driver.ReadWindowText(p2);

            // Check start/stop button (ctrlId=1297): during compilation its text is "停止"/"Stop"
            var startBtn = _driver.FindChildByCtrlId(cmpDlg, 1297, "Button");
            var btnTxt = startBtn != IntPtr.Zero ? _driver.ReadWindowText(startBtn).Trim() : "";
            bool isRunning = btnTxt.Contains("停止") || btnTxt.Equals("Stop", StringComparison.OrdinalIgnoreCase);

            // Read compile output ListBox lines directly via Win32 LB_GETTEXT + UIA fallback
            logLines = _driver.ReadAllUiaText(cmpDlg, maxDepth: 8, maxNodes: 250);
            var lb = _driver.FindChildByCtrlId(cmpDlg, 1000, "ListBox");
            if (lb != IntPtr.Zero)
            {
                var lbLines = _driver.ReadWindowListBox(lb).Select(x => x.text).Where(s => !string.IsNullOrWhiteSpace(s)).ToList();
                if (lbLines.Count > 0) logLines.AddRange(lbLines);
            }

            bool hasResultLine = logLines.Any(l =>
                Regex.IsMatch(l, @"\d+\s*错误\s*,\s*\d+\s*警告")
                || Regex.IsMatch(l, @"\d+\s*error", RegexOptions.IgnoreCase)
                || l.Trim() is "成功" or "失败" or "Success" or "Failed");

            if (hasResultLine || (!isRunning && sw.ElapsedMilliseconds >= 1200))
            {
                finished = true;
                break;
            }
            Thread.Sleep(400);
        }

        // Capture screenshot of compile dialog if requested
        string? shot = null;
        if (!string.IsNullOrWhiteSpace(screenshotPath))
        {
            _driver.TakeScreenshot($"0x{cmpDlg.ToInt64():X}", screenshotPath);
            shot = Path.GetFullPath(screenshotPath);
        }

        // Check error/warning counts
        int errors = -1, warnings = -1;
        bool passed = false;
        foreach (var line in logLines)
        {
            var m = Regex.Match(line, @"(\d+)\s*错误\s*,\s*(\d+)\s*警告");
            if (m.Success)
            {
                errors = int.Parse(m.Groups[1].Value);
                warnings = int.Parse(m.Groups[2].Value);
                passed = errors == 0;
            }
            if (line.Trim() == "成功") passed = errors <= 0;
        }
        // Fallback check on exob timestamp if Qt list text isn't exposed via UIA
        if (!finished && !string.IsNullOrEmpty(exobPath) && File.Exists(exobPath))
        {
            var age = DateTime.Now - File.GetLastWriteTime(exobPath);
            if (age.TotalSeconds < 20) passed = true;
        }

        if (closeDialogAfter)
        {
            var closeBtn = _driver.FindChildByCtrlId(cmpDlg, 1, "Button");
            if (closeBtn != IntPtr.Zero) _driver.PostWin32Click(closeBtn);
            else _driver.PostWin32Close(cmpDlg);
            Thread.Sleep(300);
        }

        return new
        {
            passed,
            errors,
            warnings,
            emtpPath,
            exobPath,
            exobExists = !string.IsNullOrEmpty(exobPath) && File.Exists(exobPath),
            screenshot = shot,
            logSummary = logLines.Where(l => l.Contains("错误") || l.Contains("警告") || l.Contains("成功") || l.Contains("字节")).Distinct().ToList()
        };
    }

    public object SimulateOffline(string mode = "start_and_capture", string? screenshotPath = null, bool closeAfterCapture = false)
    {
        var action = (mode ?? "start_and_capture").Trim().ToLowerInvariant();

        if (action == "stop")
        {
            int closed = 0;
            foreach (var p in Process.GetProcessesByName("gui_e30"))
            {
                try { p.CloseMainWindow(); if (!p.WaitForExit(1500)) p.Kill(); closed++; } catch { }
            }
            foreach (var p in Process.GetProcessesByName("com_e30"))
            {
                try { p.Kill(); } catch { }
            }
            return new { success = true, action = "stop", closedCount = closed };
        }

        var mainHwnd = _driver.FindEbMainWindow();
        _driver.PostWin32Command(mainHwnd, CMD_SIM_OFFLINE);

        // Wait up to 8s for gui_e30 main window (width >= 400)
        IntPtr simHwnd = IntPtr.Zero;
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < 8000)
        {
            var procs = Process.GetProcessesByName("gui_e30");
            if (procs.Length > 0 && procs[0].MainWindowHandle != IntPtr.Zero)
            {
                simHwnd = procs[0].MainWindowHandle;
                Thread.Sleep(800);
                break;
            }
            Thread.Sleep(300);
        }

        if (simHwnd == IntPtr.Zero)
            return new { success = false, error = "Offline simulator (gui_e30.exe) did not start within 8s." };

        object? shot = null;
        if (action != "start_only")
        {
            var outPng = string.IsNullOrWhiteSpace(screenshotPath)
                ? Path.Combine(EbProbeDriver.DefaultProbeOutDir, $"eb_sim_{DateTime.Now:yyyyMMdd_HHmmss}.png")
                : screenshotPath;
            shot = _driver.TakeScreenshot($"0x{simHwnd.ToInt64():X}", outPng);
        }

        if (closeAfterCapture)
        {
            _driver.PostWin32Close(simHwnd);
            Thread.Sleep(400);
        }

        return new
        {
            success = true,
            simulatorHwnd = $"0x{simHwnd.ToInt64():X}",
            screenshot = shot,
            closed = closeAfterCapture
        };
    }

    public object ManageWindow(
        string action,
        int? windowId = null,
        string? windowName = null,
        int? width = null,
        int? height = null,
        bool switchAfterCreate = true,
        int? underlayWindow = null,
        int? x = null,
        int? y = null,
        bool? isPopup = null,
        bool? isModal = null,
        IReadOnlyList<int>? windowIds = null)
    {
        var act = (action ?? "list").Trim().ToLowerInvariant();
        var mainHwnd = _driver.FindEbMainWindow();

        if (act == "close_active")
        {
            _driver.PostWin32Command(mainHwnd, CMD_CLOSE_WIN);
            Thread.Sleep(300);
            return new { success = true, action = act, project = GetProjectInfo() };
        }

        if (act == "switch")
        {
            if (!windowId.HasValue)
                throw new ArgumentException("windowId is required for action='switch'.");

            // Fast path: 1ms zero-dialog switch via Win32 WM_MDIACTIVATE if already open in MDI
            if (_driver.ActivateOpenMdiWindow(mainHwnd, windowId.Value))
            {
                return new
                {
                    success = true,
                    action = act,
                    method = "WM_MDIACTIVATE",
                    windowId = windowId.Value,
                    project = GetProjectInfo()
                };
            }

            // Standard path: open Window List (WM_COMMAND 57648) -> select target row via LB_SETCURSEL -> Open (ctrlId=1)
            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, error = "Window List dialog (WM_COMMAND 57648) did not open." };

            var lb = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var entries = lb != IntPtr.Zero ? _driver.ReadWindowListBox(lb) : [];
            int targetIdx = FindWindowListIndex(entries, windowId.Value);

            if (targetIdx < 0)
            {
                _driver.PostWin32Command(dlg, 2); // Close
                Thread.Sleep(250);
                return new
                {
                    success = false,
                    action = act,
                    error = $"Window ID {windowId.Value} not found in Window List.",
                    listCount = entries.Count,
                    sampleItems = entries.Take(15).Select(e => new { e.index, e.windowId, e.size, e.name, e.isOpen }).ToArray()
                };
            }

            _driver.SelectWin32ListBoxIndex(dlg, lb, 1530, targetIdx);
            _driver.PostWin32Command(dlg, 1); // Open
            Thread.Sleep(450);
            // Force explicit WM_MDIACTIVATE so freshly opened MDI child view gets MFC command-routing focus immediately!
            _driver.ActivateOpenMdiWindow(mainHwnd, windowId.Value);
            Thread.Sleep(150);
            return new
            {
                success = true,
                action = act,
                method = "WindowList_LB_SETCURSEL",
                windowId = windowId.Value,
                selectedIndex = targetIdx,
                project = GetProjectInfo()
            };
        }

        if (act == "list")
        {
            var openMdi = _driver.ListOpenMdiWindows(mainHwnd)
                .Select(w => new { hwnd = $"0x{w.hwnd.ToInt64():X}", w.windowId, w.title })
                .ToArray();

            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, openMdi, error = "Window List dialog did not open." };

            var lb = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var entries = lb != IntPtr.Zero ? _driver.ReadWindowListBox(lb) : [];
            _driver.PostWin32Command(dlg, 2); // Close
            Thread.Sleep(250);

            return new
            {
                success = true,
                action = act,
                openMdi,
                totalCount = entries.Count,
                windows = entries.Select(e => new { e.index, e.windowId, e.size, e.name, e.isOpen }).ToArray()
            };
        }

        if (act == "create")
        {
            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, error = "Window List dialog did not open." };

            var lbBefore = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var beforeEntries = lbBefore != IntPtr.Zero ? _driver.ReadWindowListBox(lbBefore) : [];

            // Click "新增..." (ctrlId=1328)
            _driver.PostWin32Command(dlg, 1328);
            var typeDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t.Contains("选择窗口类型") || t.Contains("Window Type")), 4000);
            if (typeDlg == IntPtr.Zero)
            {
                _driver.PostWin32Command(dlg, 2);
                return new { success = false, action = act, error = "Select Window Type dialog did not open." };
            }

            // Click "基本窗口" (ctrlId=1331)
            _driver.PostWin32Command(typeDlg, 1331);
            var setDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t.Contains("窗口设置") || t.Contains("Window Settings")), 4000);
            if (setDlg == IntPtr.Zero)
            {
                _driver.PostWin32Close(typeDlg);
                _driver.PostWin32Command(dlg, 2);
                return new { success = false, action = act, error = "Window Settings dialog did not open." };
            }

            // Optionally force target window ID via ctrlId=1330 (e.g. Window 500)
            var idEdit = _driver.FindChildByCtrlId(setDlg, 1330, "Edit");
            int? createdId = null;
            if (windowId.HasValue && idEdit != IntPtr.Zero)
            {
                _driver.SetWin32Text(idEdit, windowId.Value.ToString());
                createdId = windowId.Value;
            }
            else if (idEdit != IntPtr.Zero && int.TryParse(_driver.ReadWindowText(idEdit).Trim(), out var parsedId))
            {
                createdId = parsedId;
            }

            ApplyWindowSettingsDialog(setDlg, windowName, width, height, underlayWindow, x, y, isPopup, isModal);
            Thread.Sleep(150);

            // Click "确定" (ctrlId=1)
            _driver.PostWin32Command(setDlg, 1);
            Thread.Sleep(500);

            // Now back in Window List; optionally switch to the newly created window
            bool switched = false;
            if (switchAfterCreate)
            {
                var lbAfter = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
                var afterEntries = lbAfter != IntPtr.Zero ? _driver.ReadWindowListBox(lbAfter) : [];
                int idx = createdId.HasValue ? FindWindowListIndex(afterEntries, createdId.Value) : -1;
                if (idx < 0 && afterEntries.Count == beforeEntries.Count + 1)
                {
                    var oldIds = new HashSet<int?>(beforeEntries.Select(x => x.windowId));
                    idx = afterEntries.FindIndex(x => x.windowId.HasValue && !oldIds.Contains(x.windowId));
                }
                if (idx >= 0 && lbAfter != IntPtr.Zero)
                {
                    _driver.SelectWin32ListBoxIndex(dlg, lbAfter, 1530, idx);
                    _driver.PostWin32Command(dlg, 1); // Open
                    Thread.Sleep(500);
                    switched = true;
                }
                else
                {
                    _driver.PostWin32Command(dlg, 2); // Close
                    Thread.Sleep(250);
                }
            }
            else
            {
                _driver.PostWin32Command(dlg, 2); // Close
                Thread.Sleep(250);
            }

            return new
            {
                success = true,
                action = act,
                createdWindowId = createdId,
                windowName = windowName ?? "",
                switched,
                project = GetProjectInfo()
            };
        }

        if (act == "configure")
        {
            if (!windowId.HasValue)
                throw new ArgumentException("windowId is required for action='configure'.");

            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, error = "Window List dialog did not open." };

            var lb = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var entries = lb != IntPtr.Zero ? _driver.ReadWindowListBox(lb) : [];
            int targetIdx = FindWindowListIndex(entries, windowId.Value);
            if (targetIdx < 0)
            {
                _driver.PostWin32Command(dlg, 2);
                return new { success = false, action = act, error = $"Window ID {windowId.Value} not found." };
            }

            _driver.SelectWin32ListBoxIndex(dlg, lb, 1530, targetIdx);
            _driver.PostWin32Command(dlg, 3); // 设置...
            var setDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t.Contains("窗口设置") || t.Contains("Window Settings")), 4000);
            if (setDlg == IntPtr.Zero)
            {
                _driver.PostWin32Command(dlg, 2);
                return new { success = false, action = act, error = "Window Settings dialog did not open." };
            }

            bool underlayOk = ApplyWindowSettingsDialog(setDlg, windowName, width, height, underlayWindow, x, y, isPopup, isModal);
            Thread.Sleep(120);
            _driver.PostWin32Command(setDlg, 1); // 确定
            Thread.Sleep(350);
            _driver.PostWin32Command(dlg, 2); // 关闭窗口列表
            Thread.Sleep(250);

            return new
            {
                success = true,
                action = act,
                windowId = windowId.Value,
                underlayWindow,
                underlayMatched = underlayOk,
                width,
                height,
                x,
                y,
                isPopup,
                isModal
            };
        }

        if (act == "batch_underlay")
        {
            if (!underlayWindow.HasValue || windowIds is null || windowIds.Count == 0)
                throw new ArgumentException("underlayWindow and windowIds are required for action='batch_underlay'.");

            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, error = "Window List dialog did not open." };

            var lb = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var entries = lb != IntPtr.Zero ? _driver.ReadWindowListBox(lb) : [];
            int okCnt = 0;
            var failed = new List<int>();

            foreach (var wid in windowIds)
            {
                int idx = FindWindowListIndex(entries, wid);
                if (idx < 0) { failed.Add(wid); continue; }
                _driver.SelectWin32ListBoxIndex(dlg, lb, 1530, idx);
                _driver.PostWin32Command(dlg, 3); // 设置...
                var setDlg = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t.Contains("窗口设置") || t.Contains("Window Settings")), 4000);
                if (setDlg == IntPtr.Zero) { failed.Add(wid); continue; }
                bool matched = ApplyWindowSettingsDialog(setDlg, null, null, null, underlayWindow, null, null, null, null);
                Thread.Sleep(60);
                _driver.PostWin32Command(setDlg, 1); // 确定
                Thread.Sleep(200);
                if (matched) okCnt++; else failed.Add(wid);
            }

            _driver.PostWin32Command(dlg, 2); // 关闭窗口列表
            Thread.Sleep(250);

            return new
            {
                success = failed.Count == 0,
                action = act,
                underlayWindow = underlayWindow.Value,
                updatedCount = okCnt,
                totalRequested = windowIds.Count,
                failed
            };
        }

        if (act == "delete")
        {
            if (!windowId.HasValue)
                throw new ArgumentException("windowId is required for action='delete'.");

            // If target window is currently open in MDI, close it first so EBPro enables the Delete button
            if (_driver.ActivateOpenMdiWindow(mainHwnd, windowId.Value))
            {
                _driver.PostWin32Command(mainHwnd, CMD_CLOSE_WIN);
                Thread.Sleep(350);
            }

            var dlg = OpenWindowListDialog(mainHwnd);
            if (dlg == IntPtr.Zero)
                return new { success = false, action = act, error = "Window List dialog did not open." };

            var lb = _driver.FindChildByCtrlId(dlg, 1530, "ListBox");
            var entries = lb != IntPtr.Zero ? _driver.ReadWindowListBox(lb) : [];
            int targetIdx = FindWindowListIndex(entries, windowId.Value);
            if (targetIdx < 0)
            {
                _driver.PostWin32Command(dlg, 2);
                return new { success = false, action = act, error = $"Window ID {windowId.Value} not found in Window List." };
            }

            _driver.SelectWin32ListBoxIndex(dlg, lb, 1530, targetIdx);
            _driver.PostWin32Command(dlg, 5); // Delete
            Thread.Sleep(400);

            var confirm = _driver.WaitForEbDialog((t, c) => c == "#32770" && t == "EasyBuilder Pro", 2500);
            if (confirm != IntPtr.Zero)
            {
                var yesBtn = _driver.FindChildByCtrlId(confirm, 6, "Button"); // IDYES
                if (yesBtn == IntPtr.Zero) yesBtn = _driver.FindChildByCtrlId(confirm, 1, "Button"); // IDOK
                if (yesBtn != IntPtr.Zero) _driver.PostWin32Click(yesBtn);
                Thread.Sleep(350);
            }

            _driver.PostWin32Command(dlg, 2); // Close
            Thread.Sleep(250);
            return new { success = true, action = act, deletedWindowId = windowId.Value, project = GetProjectInfo() };
        }

        throw new ArgumentException($"Unsupported eb_manage_window action: {action}");
    }

    private bool ApplyWindowSettingsDialog(
        IntPtr setDlg,
        string? windowName,
        int? width,
        int? height,
        int? underlayWindow,
        int? x,
        int? y,
        bool? isPopup,
        bool? isModal)
    {
        if (!string.IsNullOrWhiteSpace(windowName))
        {
            var nameEdit = _driver.FindChildByCtrlId(setDlg, 1329, "Edit");
            if (nameEdit != IntPtr.Zero) _driver.SetWin32Text(nameEdit, windowName.Trim());
        }
        if (width.HasValue)
        {
            var wEdit = _driver.FindChildByCtrlId(setDlg, 1045, "Edit");
            if (wEdit != IntPtr.Zero) _driver.SetWin32Text(wEdit, width.Value.ToString());
        }
        if (height.HasValue)
        {
            var hEdit = _driver.FindChildByCtrlId(setDlg, 1044, "Edit");
            if (hEdit != IntPtr.Zero) _driver.SetWin32Text(hEdit, height.Value.ToString());
        }
        bool underlayOk = true;
        if (underlayWindow.HasValue)
        {
            var cb = _driver.FindChildByCtrlId(setDlg, 1486, "ComboBox");
            if (cb != IntPtr.Zero)
            {
                string prefix = underlayWindow.Value <= 0 ? "无" : $"{underlayWindow.Value}.";
                underlayOk = _driver.SelectWin32ComboBoxByPrefix(setDlg, cb, 1486, prefix);
                if (!underlayOk && underlayWindow.Value <= 0)
                    underlayOk = _driver.SelectWin32ComboBoxByPrefix(setDlg, cb, 1486, "None");
            }
            else underlayOk = false;
        }
        if (isPopup.HasValue)
        {
            var popChk = _driver.FindChildByCtrlId(setDlg, 1497, "Button");
            if (popChk != IntPtr.Zero) _driver.SetWin32CheckBox(setDlg, popChk, 1497, isPopup.Value);
        }
        if (x.HasValue)
        {
            var xEdit = _driver.FindChildByCtrlId(setDlg, 1331, "Edit");
            if (xEdit != IntPtr.Zero) _driver.SetWin32Text(xEdit, x.Value.ToString());
        }
        if (y.HasValue)
        {
            var yEdit = _driver.FindChildByCtrlId(setDlg, 1332, "Edit");
            if (yEdit != IntPtr.Zero) _driver.SetWin32Text(yEdit, y.Value.ToString());
        }
        if (isModal.HasValue)
        {
            var modChk = _driver.FindChildByCtrlId(setDlg, 1394, "Button");
            if (modChk != IntPtr.Zero) _driver.SetWin32CheckBox(setDlg, modChk, 1394, isModal.Value);
        }
        return underlayOk;
    }

    private IntPtr OpenWindowListDialog(IntPtr mainHwnd)
    {
        var existing = _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "窗口列表" || t.Contains("Window List")), 200);
        if (existing != IntPtr.Zero) return existing;
        _driver.PostWin32Command(mainHwnd, CMD_WINDOW_LIST);
        return _driver.WaitForEbDialog((t, c) => c == "#32770" && (t == "窗口列表" || t.Contains("Window List")), 4000);
    }

    private static int FindWindowListIndex(List<(int index, int? windowId, string size, string name, long itemData, string text, bool isOpen)> entries, int windowId)
    {
        var exact = entries.FindIndex(e => e.windowId == windowId);
        if (exact >= 0) return exact;
        var byData = entries.FindIndex(e => e.itemData == windowId);
        if (byData >= 0) return byData;
        return -1;
    }
}
