using System.IO;
using System.Text;
using WeintekMcp.Models;

namespace WeintekMcp.Services;

/// <summary>
/// Generates official EasyBuilder Pro import files:
/// 1) KV-X Variable.txt (UTF-16LE BOM, 16-column Tab-delimited)
/// 2) Event / Alarm Log CSV (aligned with EventLogExample.xls 29-column schema)
/// 3) Label Library CSV
/// </summary>
public static class EbTableGenerator
{
    private const string KvxHeader =
        "模块名\t变量名\t数据类型\t分配目标\t值\t保持\t常数\tOPC UA\t注释 1\t注释 2\t注释 3\t注释 4\t注释 5\t注释 6\t注释 7\t注释 8";

    /// <summary>
    /// Writes a KV STUDIO compatible Variable.txt file (UTF-16LE with BOM, CRLF)
    /// directly importable by EBPro's KEYENCE KV-8000/KV-X (Symbolic) driver.
    /// </summary>
    public static string GenerateKvxVariableTxt(IEnumerable<EbKvxTagRow> rows, string outPath)
    {
        var full = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var sb = new StringBuilder();
        sb.Append(KvxHeader).Append("\r\n");
        foreach (var r in rows)
        {
            sb.Append(r.Module ?? "").Append('\t')
              .Append(r.Name).Append('\t')
              .Append(r.DataType).Append('\t')
              .Append(r.Device ?? "").Append('\t')
              .Append(r.InitialValue ?? "").Append('\t')
              .Append(r.Retain ? "TRUE" : "FALSE").Append('\t')
              .Append(r.Constant ? "TRUE" : "FALSE").Append('\t')
              .Append("FALSE").Append('\t')
              .Append(r.Comment ?? "").Append("\t\t\t\t\t\t\t\r\n");
        }

        // Write UTF-16LE with BOM (FF FE)
        var encoding = new UnicodeEncoding(bigEndian: false, byteOrderMark: true);
        File.WriteAllText(full, sb.ToString(), encoding);
        return full;
    }

    /// <summary>
    /// Converts one or more kvstudio-mcp globals/*.tsv files into an EBPro-importable KV-X Variable.txt.
    /// </summary>
    public static (string outPath, int count) GenerateKvxVariableTxtFromTsv(IEnumerable<string> tsvFiles, string outPath)
    {
        var rows = new List<EbKvxTagRow>();
        foreach (var path in tsvFiles)
        {
            if (!File.Exists(path)) continue;
            foreach (var rawLine in File.ReadAllLines(path))
            {
                if (string.IsNullOrWhiteSpace(rawLine)) continue;
                var cols = rawLine.Split('\t');
                if (cols.Length < 2) continue;
                var name = cols[0].Trim();
                var dtype = cols[1].Trim();
                if (string.IsNullOrEmpty(name) || name.Equals("变量名", StringComparison.OrdinalIgnoreCase)) continue;
                rows.Add(new EbKvxTagRow
                {
                    Module = "",
                    Name = name,
                    DataType = dtype,
                    Device = cols.Length > 2 ? cols[2].Trim() : "",
                    InitialValue = cols.Length > 3 ? cols[3].Trim() : "",
                    Retain = cols.Length > 4 && cols[4].Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase),
                    Constant = cols.Length > 5 && cols[5].Trim().Equals("TRUE", StringComparison.OrdinalIgnoreCase),
                    Comment = cols.Length > 8 ? cols[8].Trim() : ""
                });
            }
        }
        var saved = GenerateKvxVariableTxt(rows, outPath);
        return (saved, rows.Count);
    }

    /// <summary>
    /// Generates a native, zero-dependency BIFF8 Excel 97-2003 (.xls) Event/Alarm Log file
    /// matching EBPro's official EventLogExample.xls (29-column schema), required by MT/iE/iP Event Log importer.
    /// </summary>
    public static string GenerateEventLogXls(IEnumerable<EbEventRow> rows, string outPath)
    {
        var full = Path.GetFullPath(outPath);
        if (!full.EndsWith(".xls", StringComparison.OrdinalIgnoreCase))
            full = Path.ChangeExtension(full, ".xls");
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var table = new List<object[]>();
        table.Add([
            "Category", "Priority level", "Address type", "PLC name", "Device type", "System tag",
            "User-defined tag", "Address", "Index", "Data Format", "Enable", "Set On",
            "PLC name", "Device type", "System tag", "User-defined tag", "Address", "Index",
            "Trigger condition", "", "Content", "Label lib. enable", "label lib. name", "Font",
            "Color", "Write Value", "Sound lib. enable", "Sound lib.", "Item index"
        ]);

        foreach (var r in rows)
        {
            bool isBit = r.AddressType.Equals("Bit", StringComparison.OrdinalIgnoreCase);
            bool isSym = !r.Device.Equals("Local HMI", StringComparison.OrdinalIgnoreCase)
                && !r.Address.All(char.IsDigit);

            string devType = isSym ? (isBit ? "BOOL" : "INT") : r.DeviceType;
            string dataFmt = isBit ? "16-bit Unsigned" : "16-bit Signed";
            string rgbColon = NormalizeColorColon(r.Color);
            object addrCell = (!isSym && double.TryParse(r.Address, out var addrNum)) ? addrNum : r.Address;
            object trigValCell = double.TryParse(r.TriggerValue, out var tvNum) ? tvNum : 0.0;

            table.Add([
                (double)r.Category,
                r.Priority,
                isBit ? "Bit" : "Word",
                r.Device,
                devType,
                "False",
                isSym ? "True" : "False",
                addrCell,
                "null",
                dataFmt,
                "False",
                "False",
                "Local HMI",
                "LB",
                "False",
                "False",
                0.0,
                "null",
                r.Condition,
                trigValCell,
                r.Content,
                "False",
                "",
                r.Font,
                rgbColon,
                (double)r.AckValue,
                "False",
                "",
                0.0
            ]);
        }

        WriteMinimalBiff8Xls(full, "Sheet1", table);
        return full;
    }

    private static void WriteMinimalBiff8Xls(string path, string sheetName, List<object[]> rows)
    {
        // Build Workbook BIFF8 stream
        using var wb = new MemoryStream();
        using var bw = new BinaryWriter(wb, Encoding.Unicode, leaveOpen: true);

        static void WriteRec(BinaryWriter w, ushort id, byte[] payload)
        {
            w.Write(id);
            w.Write((ushort)payload.Length);
            w.Write(payload);
        }

        // Globals BOF (0x0809): BIFF8 (0x0600), Globals (0x0005)
        WriteRec(bw, 0x0809, [0x00, 0x06, 0x05, 0x00, 0xBB, 0x0D, 0xCC, 0x07, 0x00, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00]);
        // CODEPAGE (0x0042): UTF-16LE (1200 = 0x04B0)
        WriteRec(bw, 0x0042, [0xB0, 0x04]);
        // WINDOW1 (0x003D)
        WriteRec(bw, 0x003D, [0xE0, 0x01, 0x69, 0x00, 0x07, 0x38, 0x1B, 0x20, 0x38, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x58, 0x02]);
        // Minimal required XF (0x00E0) & STYLE (0x0293)
        byte[] defaultXf = [0x00, 0x00, 0x00, 0x00, 0xF5, 0xFF, 0x20, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x20];
        for (int i = 0; i < 16; i++) WriteRec(bw, 0x00E0, defaultXf);

        // Remember BOUNDSHEET offset placeholder
        long boundsheetPos = wb.Position;
        var nameBytes = Encoding.Unicode.GetBytes(sheetName);
        var bsPayload = new byte[8 + nameBytes.Length];
        bsPayload[6] = (byte)sheetName.Length;
        bsPayload[7] = 0x01; // UTF-16LE flag
        Buffer.BlockCopy(nameBytes, 0, bsPayload, 8, nameBytes.Length);
        WriteRec(bw, 0x0085, bsPayload);

        // Globals EOF (0x000A)
        WriteRec(bw, 0x000A, []);

        // Patch BOUNDSHEET absolute stream offset
        uint sheetOffset = (uint)wb.Position;
        long savedEnd = wb.Position;
        wb.Position = boundsheetPos + 4;
        bw.Write(sheetOffset);
        wb.Position = savedEnd;

        // Worksheet BOF (0x0809): BIFF8 (0x0600), Worksheet (0x0010)
        WriteRec(bw, 0x0809, [0x00, 0x06, 0x10, 0x00, 0xBB, 0x0D, 0xCC, 0x07, 0x00, 0x00, 0x00, 0x00, 0x06, 0x00, 0x00, 0x00]);

        // DIMENSION (0x0200)
        int maxCols = rows.Count > 0 ? rows.Max(r => r.Length) : 0;
        using (var dim = new MemoryStream())
        using (var dw = new BinaryWriter(dim))
        {
            dw.Write(0u); dw.Write((uint)rows.Count);
            dw.Write((ushort)0); dw.Write((ushort)maxCols); dw.Write((ushort)0);
            WriteRec(bw, 0x0200, dim.ToArray());
        }

        // Write cells using LABEL (0x0204, inline UTF-16LE BIFF8 string - zero SST fragmentation!) and NUMBER (0x0203)
        for (int r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (int c = 0; c < row.Length; c++)
            {
                var val = row[c];
                if (val is double d)
                {
                    using var cm = new MemoryStream();
                    using var cw = new BinaryWriter(cm);
                    cw.Write((ushort)r); cw.Write((ushort)c); cw.Write((ushort)0x000F); cw.Write(d);
                    WriteRec(bw, 0x0203, cm.ToArray());
                }
                else
                {
                    var s = val?.ToString() ?? "";
                    var u = Encoding.Unicode.GetBytes(s);
                    using var cm = new MemoryStream();
                    using var cw = new BinaryWriter(cm);
                    cw.Write((ushort)r); cw.Write((ushort)c); cw.Write((ushort)0x000F);
                    cw.Write((ushort)s.Length);
                    cw.Write((byte)0x01); // UTF-16LE
                    cw.Write(u);
                    WriteRec(bw, 0x0204, cm.ToArray());
                }
            }
        }

        // Worksheet EOF
        WriteRec(bw, 0x000A, []);
        bw.Flush();

        var wbBytes = wb.ToArray();
        // Pad Workbook stream to at least 4096 bytes so it lives in regular FAT sectors (no MiniFAT needed!)
        int paddedWbLen = Math.Max(4096, ((wbBytes.Length + 511) / 512) * 512);
        var wbPadded = new byte[paddedWbLen];
        Buffer.BlockCopy(wbBytes, 0, wbPadded, 0, wbBytes.Length);
        int wbSectors = paddedWbLen / 512;

        // Assemble minimal valid OLE2 Compound Binary File:
        // Header (512B) | Sector 0: FAT | Sector 1: Directory | Sectors 2..(2+wbSectors-1): Workbook
        int totalSectors = 2 + wbSectors;
        using var ole = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var ow = new BinaryWriter(ole);

        // 1. OLE2 Header (512 bytes)
        var hdr = new byte[512];
        byte[] magic = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];
        Buffer.BlockCopy(magic, 0, hdr, 0, 8);
        BitConverter.TryWriteBytes(hdr.AsSpan(24, 2), (ushort)0x003E); // MinorVersion
        BitConverter.TryWriteBytes(hdr.AsSpan(26, 2), (ushort)0x0003); // MajorVersion 3
        BitConverter.TryWriteBytes(hdr.AsSpan(28, 2), (ushort)0xFFFE); // ByteOrder LE
        BitConverter.TryWriteBytes(hdr.AsSpan(30, 2), (ushort)9);      // SectorShift 512
        BitConverter.TryWriteBytes(hdr.AsSpan(32, 2), (ushort)6);      // MiniSectorShift 64
        BitConverter.TryWriteBytes(hdr.AsSpan(44, 4), 1);              // NumFATSectors = 1
        BitConverter.TryWriteBytes(hdr.AsSpan(48, 4), 1);              // FirstDirSector = 1
        BitConverter.TryWriteBytes(hdr.AsSpan(56, 4), 4096);           // MiniStreamCutoff = 4096
        BitConverter.TryWriteBytes(hdr.AsSpan(60, 4), -2);             // FirstMiniFATSector = ENDOFCHAIN
        BitConverter.TryWriteBytes(hdr.AsSpan(64, 4), 0);              // NumMiniFATSectors = 0
        BitConverter.TryWriteBytes(hdr.AsSpan(68, 4), -2);             // FirstDIFATSector = ENDOFCHAIN
        BitConverter.TryWriteBytes(hdr.AsSpan(72, 4), 0);              // NumDIFATSectors = 0
        // DIFAT[0] = sector 0, DIFAT[1..108] = FREESECT (-1)
        BitConverter.TryWriteBytes(hdr.AsSpan(76, 4), 0);
        for (int i = 1; i < 109; i++) BitConverter.TryWriteBytes(hdr.AsSpan(76 + i * 4, 4), -1);
        ow.Write(hdr);

        // 2. Sector 0: FAT (128 int32 entries)
        var fat = new int[128];
        Array.Fill(fat, -1); // FREESECT
        fat[0] = -3; // FATSECT
        fat[1] = -2; // Directory ENDOFCHAIN
        for (int i = 0; i < wbSectors; i++)
            fat[2 + i] = (i == wbSectors - 1) ? -2 : (2 + i + 1);
        foreach (var f in fat) ow.Write(f);

        // 3. Sector 1: Directory (4 x 128B entries: Root Entry + Workbook + 2 empty)
        var dir = new byte[512];
        static void WriteDirEntry(byte[] d, int index, string name, byte objType, int left, int right, int child, int startSec, uint size)
        {
            int off = index * 128;
            var nb = Encoding.Unicode.GetBytes(name + "\0");
            Buffer.BlockCopy(nb, 0, d, off, nb.Length);
            BitConverter.TryWriteBytes(d.AsSpan(off + 64, 2), (ushort)nb.Length);
            d[off + 66] = objType; // 5=Root, 2=Stream
            d[off + 67] = 1;       // Color = Black
            BitConverter.TryWriteBytes(d.AsSpan(off + 68, 4), left);
            BitConverter.TryWriteBytes(d.AsSpan(off + 72, 4), right);
            BitConverter.TryWriteBytes(d.AsSpan(off + 76, 4), child);
            BitConverter.TryWriteBytes(d.AsSpan(off + 116, 4), startSec);
            BitConverter.TryWriteBytes(d.AsSpan(off + 120, 4), size);
        }
        WriteDirEntry(dir, 0, "Root Entry", 5, -1, -1, 1, -2, 0);
        WriteDirEntry(dir, 1, "Workbook",   2, -1, -1, -1, 2, (uint)wbBytes.Length);
        ow.Write(dir);

        // 4. Sectors 2..: Workbook stream
        ow.Write(wbPadded);
    }

    /// <summary>
    /// Generates an official EasyBuilder Pro Event/Alarm Log CSV file (29-column schema matching EventLogExample.xls).
    /// </summary>
    public static string GenerateEventLogCsv(IEnumerable<EbEventRow> rows, string outPath)
    {
        var full = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var sb = new StringBuilder();
        // Official 29-column header matching EBPro's EventLogExample.xls
        sb.AppendLine("Category,Priority level,Address type,PLC name,Device type,System tag,User-defined tag,Address,Index,Data Format,Enable,Set On,PLC name,Device type,System tag,User-defined tag,Address,Index,Trigger condition,,Content,Label lib. enable,label lib. name,Font,Color,Write Value,Sound lib. enable,Sound lib.,Item index");

        foreach (var r in rows)
        {
            bool isBit = r.AddressType.Equals("Bit", StringComparison.OrdinalIgnoreCase);
            bool isSym = !r.Device.Equals("Local HMI", StringComparison.OrdinalIgnoreCase)
                && !r.Address.All(char.IsDigit);

            string devType = isSym ? (isBit ? "BOOL" : "INT") : r.DeviceType;
            string dataFmt = isBit ? "16-bit Unsigned" : "16-bit Signed";
            string rgbColon = NormalizeColorColon(r.Color);

            var cols = new[]
            {
                r.Category.ToString(),
                r.Priority,
                isBit ? "Bit" : "Word",
                r.Device,
                devType,
                "False",
                isSym ? "True" : "False",
                r.Address,
                "null",
                dataFmt,
                "False",
                "False",
                "Local HMI",
                "LB",
                "False",
                "False",
                "0",
                "null",
                r.Condition,
                r.TriggerValue,
                r.Content,
                "False",
                "",
                r.Font,
                rgbColon,
                r.AckValue.ToString(),
                "False",
                "",
                "0"
            };
            sb.AppendLine(string.Join(",", cols.Select(CsvEscape)));
        }

        // UTF-8 with BOM for proper Chinese rendering in EBPro CSV importer
        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return full;
    }

    /// <summary>
    /// Generates an EasyBuilder Pro Label Library CSV file.
    /// </summary>
    public static string GenerateLabelLibCsv(IEnumerable<EbLabelRow> rows, string outPath)
    {
        var full = Path.GetFullPath(outPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);

        var sb = new StringBuilder();
        sb.AppendLine("Tag Name,State,Language 1");
        foreach (var row in rows)
        {
            for (int i = 0; i < row.States.Count; i++)
            {
                sb.AppendLine($"{CsvEscape(row.Name)},{i},{CsvEscape(row.States[i])}");
            }
        }
        File.WriteAllText(full, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return full;
    }

    private static string NormalizeColorColon(string color)
    {
        if (string.IsNullOrWhiteSpace(color)) return "255:92:92";
        var c = color.Trim();
        if (c.Contains(':')) return c;
        if (c.StartsWith('#') && c.Length == 7)
        {
            int r = Convert.ToInt32(c.Substring(1, 2), 16);
            int g = Convert.ToInt32(c.Substring(3, 2), 16);
            int b = Convert.ToInt32(c.Substring(5, 2), 16);
            return $"{r}:{g}:{b}";
        }
        return "255:92:92";
    }

    private static string CsvEscape(string s)
    {
        s ??= "";
        if (s.Contains(',') || s.Contains('"') || s.Contains('\n') || s.Contains('\r'))
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        return s;
    }
}
