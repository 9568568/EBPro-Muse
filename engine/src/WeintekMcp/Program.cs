using System.IO;
using System.Text;
using System.Text.Json;
using WeintekMcp.Mcp;
using WeintekMcp.Models;
using WeintekMcp.Services;

Console.OutputEncoding = new UTF8Encoding(false);

if (args.Length > 0 && args[0] == "--cli")
{
    var exitCode = RunCli(args.Skip(1).ToArray());
    Environment.Exit(exitCode);
}
else
{
    var server = new McpServer();
    await server.RunStdioAsync();
}

static int RunCli(string[] cliArgs)
{
    var opts = new JsonSerializerOptions
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    if (cliArgs.Length == 0)
    {
        Console.WriteLine("Usage: WeintekMcp --cli <windows|info|build-clip <spec.json> <out.bin>|gen-alarms <alarms.json> <out.csv>|gen-kvx-tags <out.txt> <tsv...>|inspect-bin <file.bin>>");
        return 1;
    }

    var driver = new EbProbeDriver();
    var clip = new EbClipboardEngine();
    var wf = new EbWorkflowService(driver, clip);

    try
    {
        object res = cliArgs[0].ToLowerInvariant() switch
        {
            "windows" => driver.ProbeWindows(includeHidden: false),
            "info" => wf.GetProjectInfo(),
            "build-clip" => BuildClipCli(clip, cliArgs[1], cliArgs[2], opts),
            "gen-alarms" => GenAlarmsCli(cliArgs[1], cliArgs[2], opts),
            "gen-kvx-tags" => GenKvxTagsCli(cliArgs[1], cliArgs.Skip(2).ToArray()),
            "inspect-bin" => EbClipboardEngine.InspectBlobSummary(File.ReadAllBytes(cliArgs[1])),
            _ => throw new ArgumentException($"Unknown CLI command: {cliArgs[0]}")
        };
        Console.WriteLine(JsonSerializer.Serialize(res, opts));
        return 0;
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(JsonSerializer.Serialize(new { error = ex.Message }, opts));
        return 2;
    }
}

static object BuildClipCli(EbClipboardEngine clip, string specJsonPath, string outBinPath, JsonSerializerOptions opts)
{
    var specs = JsonSerializer.Deserialize<List<EbObjectSpec>>(File.ReadAllText(specJsonPath), opts)
        ?? throw new InvalidDataException("Invalid object spec JSON.");
    var blob = clip.BuildClipboardBlob(specs);
    var full = Path.GetFullPath(outBinPath);
    Directory.CreateDirectory(Path.GetDirectoryName(full)!);
    File.WriteAllBytes(full, blob);
    return new { success = true, objectCount = specs.Count, bytes = blob.Length, outBinPath = full };
}

static object GenAlarmsCli(string alarmsJsonPath, string outPath, JsonSerializerOptions opts)
{
    var rows = JsonSerializer.Deserialize<List<EbEventRow>>(File.ReadAllText(alarmsJsonPath), opts)
        ?? throw new InvalidDataException("Invalid alarms JSON.");
    var saved = outPath.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)
        ? EbTableGenerator.GenerateEventLogCsv(rows, outPath)
        : EbTableGenerator.GenerateEventLogXls(rows, outPath);
    return new { success = true, rowCount = rows.Count, outPath = saved };
}

static object GenKvxTagsCli(string outTxtPath, string[] tsvPaths)
{
    var (saved, count) = EbTableGenerator.GenerateKvxVariableTxtFromTsv(tsvPaths, outTxtPath);
    return new { success = true, tagCount = count, outTxtPath = saved };
}
