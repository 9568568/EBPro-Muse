using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using WeintekMcp.Models;
using WeintekMcp.Services;

namespace WeintekMcp.Mcp;

public sealed class McpServer
{
    private readonly EbProbeDriver _driver = new();
    private readonly EbClipboardEngine _clip = new();
    private readonly EbWorkflowService _workflow;

    public McpServer()
    {
        _workflow = new EbWorkflowService(_driver, _clip);
    }

    private static readonly JsonSerializerOptions JsonOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false
    };

    private static readonly JsonSerializerOptions PrettyOpts = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public async Task RunStdioAsync()
    {
        Console.InputEncoding = new UTF8Encoding(false);
        Console.OutputEncoding = new UTF8Encoding(false);

        using var reader = new StreamReader(Console.OpenStandardInput(), new UTF8Encoding(false));
        using var writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true };

        while (true)
        {
            var line = await reader.ReadLineAsync();
            if (line is null) break;
            if (string.IsNullOrWhiteSpace(line)) continue;

            try
            {
                var req = JsonNode.Parse(line)?.AsObject();
                if (req is null) continue;

                var id = req["id"];
                var method = req["method"]?.GetValue<string>() ?? "";
                var @params = req["params"]?.AsObject();
                if (id is null) continue;

                try
                {
                    var result = method switch
                    {
                        "initialize" => HandleInitialize(@params),
                        "ping" => new JsonObject(),
                        "tools/list" => HandleToolsList(),
                        "tools/call" => HandleToolsCall(@params),
                        _ => throw new NotSupportedException($"Unknown method: {method}")
                    };

                    var resp = new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id.DeepClone(),
                        ["result"] = result
                    };
                    await writer.WriteLineAsync(resp.ToJsonString(JsonOpts));
                }
                catch (Exception ex)
                {
                    var err = new JsonObject
                    {
                        ["jsonrpc"] = "2.0",
                        ["id"] = id.DeepClone(),
                        ["error"] = new JsonObject
                        {
                            ["code"] = -32603,
                            ["message"] = ex.Message
                        }
                    };
                    await writer.WriteLineAsync(err.ToJsonString(JsonOpts));
                }
            }
            catch (Exception ex)
            {
                await Console.Error.WriteLineAsync($"[weintek-mcp] parse error: {ex.Message}");
            }
        }
    }

    private static JsonObject HandleInitialize(JsonObject? @params)
    {
        var clientVersion = @params?["protocolVersion"]?.GetValue<string>() ?? "2024-11-05";
        return new JsonObject
        {
            ["protocolVersion"] = clientVersion,
            ["capabilities"] = new JsonObject
            {
                ["tools"] = new JsonObject { ["listChanged"] = false }
            },
            ["serverInfo"] = new JsonObject
            {
                ["name"] = "weintek-mcp",
                ["version"] = "1.9.0"
            }
        };
    }

    private static JsonObject HandleToolsList()
    {
        var tools = new JsonArray
        {
            // === 9 Core MVP Workflow Tools ===
            ToolDef("eb_get_project_info", "Read currently open EasyBuilder Pro project name, HMI model/resolution, active window ID, and available clipboard templates.",
                new JsonObject { ["type"] = "object", ["properties"] = new JsonObject() }),

            ToolDef("eb_screenshot", "Capture a PNG screenshot of EasyBuilder Pro, a dialog, or the offline simulator (gui_e30).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["hwndHex"] = new JsonObject { ["type"] = "string" },
                        ["outputPath"] = new JsonObject { ["type"] = "string" },
                        ["fullScreen"] = new JsonObject { ["type"] = "boolean" }
                    }
                }),

            ToolDef("eb_capture_template", "Copy the currently selected object in EBPro and save its native EBClipboardObject stream as a reusable named prototype in the templates directory.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "templateName" },
                    ["properties"] = new JsonObject
                    {
                        ["templateName"] = new JsonObject { ["type"] = "string", ["description"] = "Template name (e.g. rect, text, bitlamp, setbit, numeric, funckey)." }
                    }
                }),

            ToolDef("eb_read_window", "Read back all objects (or currently selected objects) from an EasyBuilder Pro window by decoding its native EBClipboardObject stream into full structured JSON: coordinates, colors, labels, multi-state states/option_list items & listStyle, read/write dual addresses, securityClass/hide/popup, register enableCondition, switchMode, holdTimeSec, numeric constant & dynamic limits, scaling, ASCII wordCount, and func_key targetWindow.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["windowId"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional window ID to switch to before reading." },
                        ["selectAll"] = new JsonObject { ["type"] = "boolean", ["description"] = "Select all objects in window before copying (default true; false reads only current selection)." },
                        ["saveJsonPath"] = new JsonObject { ["type"] = "string", ["description"] = "Optional path to save the decoded JSON snapshot." }
                    }
                }),

            ToolDef("eb_paste_objects", "Batch-generate N HMI objects (rect, text, bit_lamp, set_bit, toggle_switch, word_lamp, word_switch, option_list, numeric, ascii, func_key) with exact coordinates, RGB colors, labels, multi-state texts/items, Multi-PLC symbolic tags (KEYENCE KV-8000/KV-X, OMRON EtherNet/IP (NJ/NX Series)) or Local HMI LB/LW addresses, separate read/write addresses, security classes/popups, register enableCondition interlocks, holdTimeSec, linear scaling, and constant/dynamic limits, then paste into the active EBPro window with zero offset.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["objects"] = new JsonObject
                        {
                            ["type"] = "array",
                            ["description"] = "List of EbObjectSpec items (or provide jsonPath to load from a JSON file).",
                            ["items"] = new JsonObject { ["type"] = "object" }
                        },
                        ["jsonPath"] = new JsonObject { ["type"] = "string", ["description"] = "Optional path to a UTF-8 JSON file containing an array of EbObjectSpec objects." },
                        ["clearCanvasFirst"] = new JsonObject { ["type"] = "boolean", ["description"] = "Clear existing objects on current window before pasting (default false)." },
                        ["plcDeviceName"] = new JsonObject { ["type"] = "string", ["description"] = "Default PLC device name (e.g. 'KEYENCE KV-8000/KV-X' or 'OMRON EtherNet/IP (NJ/NX Series)')." },
                        ["saveBlobPath"] = new JsonObject { ["type"] = "string", ["description"] = "Optional path to also save the generated .bin clipboard payload." }
                    }
                }),

            ToolDef("eb_import_kvx_tags", "Import KEYENCE KV-8000/KV-X symbolic tags into EBPro from Variable.txt, kvstudio-mcp globals/*.tsv files, or structured rows.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["variableTxtPath"] = new JsonObject { ["type"] = "string" },
                        ["tsvFiles"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" } },
                        ["rows"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } }
                    }
                }),

            ToolDef("eb_import_event_log", "Generate an official EBPro Event/Alarm Log CSV and automatically import it into the open project's Event Log dialog.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["csvPath"] = new JsonObject { ["type"] = "string" },
                        ["rows"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } }
                    }
                }),

            ToolDef("eb_import_label_lib", "Generate an official EBPro Label Library CSV and automatically import it into the open project.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["csvPath"] = new JsonObject { ["type"] = "string" },
                        ["rows"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } }
                    }
                }),

            ToolDef("eb_manage_window", "Zero-coordinate HMI window management via Win32 WM_COMMAND 57648 (Window List) & WM_MDIACTIVATE: list, create, switch, configure, batch_underlay, delete, or close_active.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "action" },
                    ["properties"] = new JsonObject
                    {
                        ["action"] = new JsonObject { ["type"] = "string", ["description"] = "list | create | switch | configure | batch_underlay | delete | close_active" },
                        ["windowId"] = new JsonObject { ["type"] = "integer", ["description"] = "Target window ID (optional custom ID for create, required for switch/configure/delete)." },
                        ["windowName"] = new JsonObject { ["type"] = "string", ["description"] = "Window name (for create/configure)." },
                        ["width"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional custom width (for create/configure)." },
                        ["height"] = new JsonObject { ["type"] = "integer", ["description"] = "Optional custom height (for create/configure)." },
                        ["switchAfterCreate"] = new JsonObject { ["type"] = "boolean", ["description"] = "Automatically open & activate the newly created window (default true)." },
                        ["underlayWindow"] = new JsonObject { ["type"] = "integer", ["description"] = "Underlay/overlap window ID (e.g. 500, or 0 for None) for create/configure/batch_underlay." },
                        ["x"] = new JsonObject { ["type"] = "integer", ["description"] = "Popup start X coordinate." },
                        ["y"] = new JsonObject { ["type"] = "integer", ["description"] = "Popup start Y coordinate." },
                        ["isPopup"] = new JsonObject { ["type"] = "boolean", ["description"] = "Set Popup Window checkbox (ctrlId 1497)." },
                        ["isModal"] = new JsonObject { ["type"] = "boolean", ["description"] = "Set Modal/Exclusive checkbox (ctrlId 1394)." },
                        ["windowIds"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" }, ["description"] = "List of window IDs for batch_underlay." }
                    }
                }),

            ToolDef("eb_compile", "Save the open EBPro project, trigger F5 compilation, parse error/warning counts and .exob path, and optionally capture the compile dialog screenshot.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["saveFirst"] = new JsonObject { ["type"] = "boolean" },
                        ["closeDialogAfter"] = new JsonObject { ["type"] = "boolean" },
                        ["screenshotPath"] = new JsonObject { ["type"] = "string" }
                    }
                }),

            ToolDef("eb_simulate", "Start or stop EBPro offline simulator (Ctrl+T -> gui_e30.exe) and capture a screenshot of the simulated HMI screen.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["mode"] = new JsonObject { ["type"] = "string", ["description"] = "start_and_capture (default) | start_only | stop" },
                        ["screenshotPath"] = new JsonObject { ["type"] = "string" },
                        ["closeAfterCapture"] = new JsonObject { ["type"] = "boolean" }
                    }
                }),

            // === 3 Low-Level Diagnostic / Fallback Tools ===
            ToolDef("eb_probe_windows", "Enumerate EasyBuilder Pro / gui_e30 processes and visible top-level windows/dialogs.",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject { ["includeHidden"] = new JsonObject { ["type"] = "boolean" } }
                }),

            ToolDef("eb_dump_ui_tree", "Dump UIA and Win32 child control tree of an EBPro window or dialog for diagnostics (with 6s MTA timeout protection).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["properties"] = new JsonObject
                    {
                        ["hwndHex"] = new JsonObject { ["type"] = "string" },
                        ["maxDepth"] = new JsonObject { ["type"] = "integer" },
                        ["maxNodes"] = new JsonObject { ["type"] = "integer" },
                        ["includeWin32Children"] = new JsonObject { ["type"] = "boolean" },
                        ["skipUia"] = new JsonObject { ["type"] = "boolean" },
                        ["filter"] = new JsonObject { ["type"] = "string" }
                    }
                }),

            ToolDef("eb_ui_action", "Low-level UI/Win32 action fallback (focus, click, double_click, send_keys, click_uia, win32_set_text, win32_click, win32_command, probe_commands, close_window).",
                new JsonObject
                {
                    ["type"] = "object",
                    ["required"] = new JsonArray { "action" },
                    ["properties"] = new JsonObject
                    {
                        ["action"] = new JsonObject { ["type"] = "string" },
                        ["hwndHex"] = new JsonObject { ["type"] = "string" },
                        ["x"] = new JsonObject { ["type"] = "integer" },
                        ["y"] = new JsonObject { ["type"] = "integer" },
                        ["text"] = new JsonObject { ["type"] = "string" },
                        ["uiaName"] = new JsonObject { ["type"] = "string" },
                        ["commandId"] = new JsonObject { ["type"] = "integer" },
                        ["commandIds"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "integer" } },
                        ["waitMs"] = new JsonObject { ["type"] = "integer" }
                    }
                })
        };

        return new JsonObject { ["tools"] = tools };
    }

    private static JsonObject ToolDef(string name, string desc, JsonObject inputSchema) => new()
    {
        ["name"] = name,
        ["description"] = desc,
        ["inputSchema"] = inputSchema
    };

    private JsonObject HandleToolsCall(JsonObject? @params)
    {
        var name = @params?["name"]?.GetValue<string>() ?? "";
        var args = @params?["arguments"]?.AsObject() ?? new JsonObject();

        object result = name switch
        {
            "eb_get_project_info" => _workflow.GetProjectInfo(),

            "eb_screenshot" => _driver.TakeScreenshot(
                args["hwndHex"]?.GetValue<string>(),
                args["outputPath"]?.GetValue<string>(),
                args["fullScreen"]?.GetValue<bool>() ?? false),

            "eb_capture_template" => _workflow.CaptureTemplate(
                args["templateName"]?.GetValue<string>() ?? throw new ArgumentException("templateName required")),

            "eb_read_window" => _workflow.ReadWindowObjects(
                args["windowId"]?.GetValue<int>(),
                args["selectAll"]?.GetValue<bool>() ?? true,
                args["saveJsonPath"]?.GetValue<string>()),

            "eb_paste_objects" => _workflow.PasteObjects(
                !string.IsNullOrWhiteSpace(args["jsonPath"]?.GetValue<string>())
                    ? JsonSerializer.Deserialize<List<EbObjectSpec>>(File.ReadAllText(args["jsonPath"]!.GetValue<string>(), Encoding.UTF8), JsonOpts) ?? []
                    : JsonSerializer.Deserialize<List<EbObjectSpec>>(args["objects"]?.ToJsonString() ?? "[]", JsonOpts) ?? [],
                args["clearCanvasFirst"]?.GetValue<bool>() ?? false,
                args["plcDeviceName"]?.GetValue<string>(),
                args["saveBlobPath"]?.GetValue<string>()),

            "eb_import_kvx_tags" => _workflow.ImportKvxTags(
                args["variableTxtPath"]?.GetValue<string>(),
                args["tsvFiles"] is not null ? JsonSerializer.Deserialize<List<string>>(args["tsvFiles"]!.ToJsonString(), JsonOpts) : null,
                args["rows"] is not null ? JsonSerializer.Deserialize<List<EbKvxTagRow>>(args["rows"]!.ToJsonString(), JsonOpts) : null),

            "eb_import_event_log" => _workflow.ImportEventLog(
                args["xlsPath"]?.GetValue<string>() ?? args["csvPath"]?.GetValue<string>(),
                args["rows"] is not null ? JsonSerializer.Deserialize<List<EbEventRow>>(args["rows"]!.ToJsonString(), JsonOpts) : null),

            "eb_import_label_lib" => _workflow.ImportLabelLib(
                args["csvPath"]?.GetValue<string>(),
                args["rows"] is not null ? JsonSerializer.Deserialize<List<EbLabelRow>>(args["rows"]!.ToJsonString(), JsonOpts) : null),

            "eb_manage_window" => _workflow.ManageWindow(
                args["action"]?.GetValue<string>() ?? "list",
                args["windowId"]?.GetValue<int>(),
                args["windowName"]?.GetValue<string>(),
                args["width"]?.GetValue<int>(),
                args["height"]?.GetValue<int>(),
                args["switchAfterCreate"]?.GetValue<bool>() ?? true,
                args["underlayWindow"]?.GetValue<int>(),
                args["x"]?.GetValue<int>(),
                args["y"]?.GetValue<int>(),
                args["isPopup"]?.GetValue<bool>(),
                args["isModal"]?.GetValue<bool>(),
                args["windowIds"] is not null ? JsonSerializer.Deserialize<List<int>>(args["windowIds"]!.ToJsonString(), JsonOpts) : null),

            "eb_compile" => _workflow.CompileProject(
                args["saveFirst"]?.GetValue<bool>() ?? true,
                args["closeDialogAfter"]?.GetValue<bool>() ?? true,
                args["screenshotPath"]?.GetValue<string>()),

            "eb_simulate" => _workflow.SimulateOffline(
                args["mode"]?.GetValue<string>() ?? "start_and_capture",
                args["screenshotPath"]?.GetValue<string>(),
                args["closeAfterCapture"]?.GetValue<bool>() ?? false),

            "eb_probe_windows" => _driver.ProbeWindows(args["includeHidden"]?.GetValue<bool>() ?? false),

            "eb_dump_ui_tree" => _driver.DumpUiTree(
                args["hwndHex"]?.GetValue<string>(),
                args["maxDepth"]?.GetValue<int>() ?? 5,
                args["maxNodes"]?.GetValue<int>() ?? 400,
                args["includeWin32Children"]?.GetValue<bool>() ?? true,
                args["filter"]?.GetValue<string>(),
                args["skipUia"]?.GetValue<bool>() ?? false),

            "eb_ui_action" => args["action"]?.GetValue<string>() == "probe_commands"
                ? _driver.ProbeCommands(
                    JsonSerializer.Deserialize<int[]>(args["commandIds"]?.ToJsonString() ?? "[]") ?? [],
                    args["waitMs"]?.GetValue<int>() ?? 350)
                : _driver.UiAction(
                    args["action"]?.GetValue<string>() ?? throw new ArgumentException("action required"),
                    args["hwndHex"]?.GetValue<string>(),
                    args["x"]?.GetValue<int>(),
                    args["y"]?.GetValue<int>(),
                    args["text"]?.GetValue<string>(),
                    args["uiaName"]?.GetValue<string>(),
                    args["commandId"]?.GetValue<int>(),
                    null, null,
                    args["waitMs"]?.GetValue<int>() ?? 300),

            _ => throw new NotSupportedException($"Unknown tool: {name}")
        };

        var text = JsonSerializer.Serialize(result, PrettyOpts);
        return new JsonObject
        {
            ["content"] = new JsonArray
            {
                new JsonObject { ["type"] = "text", ["text"] = text }
            }
        };
    }
}
