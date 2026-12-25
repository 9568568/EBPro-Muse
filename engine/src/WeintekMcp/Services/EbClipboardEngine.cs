using System.IO;
using System.Text;
using WeintekMcp.Models;

namespace WeintekMcp.Services;

/// <summary>
/// Lossless MFC CArchive / CObList serializer & patcher for EasyBuilder Pro's native
/// "EBClipboardObject" clipboard format. Never touches proprietary .emtp files on disk;
/// all objects enter EBPro via official clipboard paste with full native Undo support.
/// </summary>
public sealed class EbClipboardEngine
{
    public const string ClipboardFormatName = "EBClipboardObject";
    public const string DefaultPlcDevice = "KEYENCE KV-8000/KV-X";
    public const string OmronNjNxDevice = "OMRON EtherNet/IP (NJ/NX Series)";
    public const string LocalHmiDevice = "Local HMI";
    // EBPro-Muse profile (497s/MT8106iP): LS XBM/XBC/XGK CPU DIRECT, driver ID 92,
    // device type codes PW_Bit=1 / MW_Bit=2 (see engine/PROFILE-497S.md).
    public const string LsDevice = "LS XBM/XBC/XGK CPU DIRECT";

    /// <summary>
    /// Known EasyBuilder Pro PLC driver IDs (stored as uint16 LE in EBClipboardObject header 0x52+ device table).
    /// </summary>
    public static readonly Dictionary<string, ushort> KnownDriverIds = new(StringComparer.OrdinalIgnoreCase)
    {
        [LocalHmiDevice] = 0x00FF,       // 255 - Local HMI
        [DefaultPlcDevice] = 0x024B,     // 587 - KEYENCE KV-8000/KV-X (Symbolic)
        [OmronNjNxDevice] = 0x01BD,      // 445 - OMRON EtherNet/IP (NJ/NX Series)
        [LsDevice] = 92,                 // LS XBM/XBC/XGK CPU DIRECT (EBPro-Muse profile)
    };

    public static string NormalizeDeviceName(string? device)
    {
        if (string.IsNullOrWhiteSpace(device)) return "";
        var d = device.Trim();
        if (d.Equals("OMRON NJ/NX", StringComparison.OrdinalIgnoreCase)
            || d.Equals("OMRON NJ", StringComparison.OrdinalIgnoreCase)
            || d.Equals("OMRON NX", StringComparison.OrdinalIgnoreCase)
            || d.Equals("OMRON", StringComparison.OrdinalIgnoreCase))
            return OmronNjNxDevice;
        if (d.Equals("LS", StringComparison.OrdinalIgnoreCase)
            || d.Equals("LS XBM/XBC/XGK", StringComparison.OrdinalIgnoreCase)
            || d.Equals("XBM/XBC/XGK CPU DIRECT", StringComparison.OrdinalIgnoreCase))
            return LsDevice;
        if (d.Equals("KEYENCE KV-X", StringComparison.OrdinalIgnoreCase)
            || d.Equals("KV-X", StringComparison.OrdinalIgnoreCase)
            || d.Equals("KEYENCE", StringComparison.OrdinalIgnoreCase))
            return DefaultPlcDevice;
        return d;
    }

    public static ushort ResolveDriverId(string deviceName)
    {
        var norm = NormalizeDeviceName(deviceName);
        if (KnownDriverIds.TryGetValue(norm, out var exact))
            return exact;
        if (norm.Contains("OMRON", StringComparison.OrdinalIgnoreCase)
            && (norm.Contains("NJ", StringComparison.OrdinalIgnoreCase)
                || norm.Contains("NX", StringComparison.OrdinalIgnoreCase)
                || norm.Contains("EtherNet/IP", StringComparison.OrdinalIgnoreCase)))
            return 0x01BD;
        if (norm.Contains("KEYENCE", StringComparison.OrdinalIgnoreCase))
            return 0x024B;
        if (norm.Contains("LS XBM", StringComparison.OrdinalIgnoreCase)
            || norm.Contains("XBC/XGK", StringComparison.OrdinalIgnoreCase))
            return 92;
        return 0x024B;
    }

    public static bool IsLsDevice(string? device) =>
        NormalizeDeviceName(device).Equals(LsDevice, StringComparison.OrdinalIgnoreCase);

    /// <summary>LS profile address-type code, or null when addrType is not PW/MW family.</summary>
    public static byte? LsAddrTypeCode(string? addrType) =>
        (addrType ?? "").Trim().ToUpperInvariant() switch
        {
            "PW" or "PW_BIT" or "P" => (byte)1,   // PW_Bit
            "MW" or "MW_BIT" or "M" => (byte)2,   // MW_Bit
            _ => null
        };

    /// <summary>
    /// Rebuilds the EBClipboardObject header device table (starting at 0x52) dynamically based on
    /// the actual PLC device(s) referenced by specs, so Local-HMI-only, KEYENCE KV-X, OMRON NJ/NX,
    /// and multi-PLC screens all carry exact driver IDs without phantom devices.
    /// </summary>
    private static byte[] RebuildHeaderDeviceTable(byte[] header, IReadOnlyList<EbObjectSpec> specs, string? defaultPlc)
    {
        const int devTableOff = 0x52;
        if (header.Length <= devTableOff) return header;

        var plcDevices = new List<string>();
        void AddIfPlc(string? rawDev)
        {
            var dev = NormalizeDeviceName(rawDev);
            if (string.IsNullOrWhiteSpace(dev) || dev.Equals(LocalHmiDevice, StringComparison.OrdinalIgnoreCase))
                return;
            if (!plcDevices.Any(x => x.Equals(dev, StringComparison.OrdinalIgnoreCase)))
                plcDevices.Add(dev);
        }

        foreach (var s in specs)
        {
            if (!string.IsNullOrWhiteSpace(s.Device))
            {
                AddIfPlc(s.Device);
            }
            else if (!string.IsNullOrWhiteSpace(s.Address))
            {
                var at = (s.AddrType ?? "").Trim().ToUpperInvariant();
                bool sym = at is "SYMBOL" or "BOOL" or "SINT" or "INT" or "UINT" or "DINT" or "UDINT" or "REAL" or "LREAL" or "STRING"
                    || (!s.Address.All(char.IsDigit) && at is "");
                if (sym) AddIfPlc(defaultPlc);
            }
            if (s.DynamicLimit && !string.IsNullOrWhiteSpace(s.LimitDevice))
                AddIfPlc(s.LimitDevice);
            if (!string.IsNullOrWhiteSpace(s.WriteDevice))
                AddIfPlc(s.WriteDevice);
            else if (!string.IsNullOrWhiteSpace(s.WriteAddress) && !s.WriteAddress.All(char.IsDigit))
                AddIfPlc(defaultPlc);
            if (!string.IsNullOrWhiteSpace(s.EnableDevice))
                AddIfPlc(s.EnableDevice);
            else if (!string.IsNullOrWhiteSpace(s.EnableAddress) && !s.EnableAddress.All(char.IsDigit))
                AddIfPlc(defaultPlc);
        }

        using var ms = new MemoryStream();
        ms.Write(header, 0, devTableOff);
        Span<byte> u32 = stackalloc byte[4];

        // Device count = Local HMI + distinct PLC devices
        BitConverter.TryWriteBytes(u32, (uint)(1 + plcDevices.Count));
        ms.Write(u32);

        void WriteDevEntry(string name, ushort driverId)
        {
            Span<byte> u16 = stackalloc byte[2];
            var ascii = Encoding.ASCII.GetBytes(name);
            BitConverter.TryWriteBytes(u16, (ushort)ascii.Length);
            ms.Write(u16);
            ms.Write(ascii);
            BitConverter.TryWriteBytes(u16, driverId);
            ms.Write(u16);
            ms.WriteByte(0x00);
        }

        WriteDevEntry(LocalHmiDevice, 0x00FF);
        foreach (var dev in plcDevices)
            WriteDevEntry(dev, ResolveDriverId(dev));

        // 1-byte trailer before CObList object count
        ms.WriteByte(0x00);
        return ms.ToArray();
    }

    private static readonly byte[] CPartClassHdr = BuildClassHeader("CPartObject");
    private static readonly byte[] CDrawClassHdr = BuildClassHeader("CDrawObject");
    private static readonly byte[] ShapeRectGuid =
        [0xE2, 0x4F, 0x0E, 0xA5, 0x35, 0x5F, 0x58, 0xEB, 0xAC, 0x5E, 0xAE, 0xD0, 0x81, 0x7D, 0x45, 0xF3];

    public string TemplatesDir { get; }

    public EbClipboardEngine(string? templatesDir = null)
    {
        TemplatesDir = templatesDir ?? ResolveTemplatesDir();
    }

    private static string ResolveTemplatesDir()
    {
        var envDir = Environment.GetEnvironmentVariable("WEINTEK_MCP_TEMPLATES_DIR");
        if (!string.IsNullOrWhiteSpace(envDir) && Directory.Exists(envDir))
            return Path.GetFullPath(envDir);

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "templates"),
            Path.Combine(Directory.GetCurrentDirectory(), "templates"),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "templates")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "templates")),
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "templates"))
        };
        foreach (var c in candidates)
            if (Directory.Exists(c) && File.Exists(Path.Combine(c, "text.bin"))) return c;
        foreach (var c in candidates)
            if (Directory.Exists(c)) return c;
        return Path.Combine(AppContext.BaseDirectory, "templates");
    }

    public static byte[] BuildClassHeader(string className)
    {
        var ascii = Encoding.ASCII.GetBytes(className);
        var buf = new byte[6 + ascii.Length];
        buf[0] = 0xFF;
        buf[1] = 0xFF;
        buf[2] = 0x01;
        buf[3] = 0x00;
        BitConverter.TryWriteBytes(buf.AsSpan(4, 2), (ushort)ascii.Length);
        Buffer.BlockCopy(ascii, 0, buf, 6, ascii.Length);
        return buf;
    }

    public static byte[] EncodeMfcUnicodeString(string s)
    {
        s ??= "";
        var utf16 = Encoding.Unicode.GetBytes(s);
        if (s.Length < 0xFF)
        {
            var res = new byte[4 + utf16.Length];
            res[0] = 0xFF; res[1] = 0xFE; res[2] = 0xFF; res[3] = (byte)s.Length;
            Buffer.BlockCopy(utf16, 0, res, 4, utf16.Length);
            return res;
        }
        else
        {
            var res = new byte[6 + utf16.Length];
            res[0] = 0xFF; res[1] = 0xFE; res[2] = 0xFF; res[3] = 0xFF;
            BitConverter.TryWriteBytes(res.AsSpan(4, 2), (ushort)s.Length);
            Buffer.BlockCopy(utf16, 0, res, 6, utf16.Length);
            return res;
        }
    }

    public static (string text, int nextOffset) ReadMfcUnicodeString(byte[] data, int offset)
    {
        if (offset + 4 > data.Length || data[offset] != 0xFF || data[offset + 1] != 0xFE || data[offset + 2] != 0xFF)
            throw new InvalidDataException($"Expected MFC Unicode CString marker at 0x{offset:X}.");

        int len;
        int strStart;
        if (data[offset + 3] < 0xFF)
        {
            len = data[offset + 3];
            strStart = offset + 4;
        }
        else
        {
            len = BitConverter.ToUInt16(data, offset + 4);
            strStart = offset + 6;
        }
        var text = Encoding.Unicode.GetString(data, strStart, len * 2);
        return (text, strStart + len * 2);
    }

    public static byte[] ParseColorRef(string? hexColor, byte[] fallback)
    {
        if (string.IsNullOrWhiteSpace(hexColor)) return (byte[])fallback.Clone();
        var h = hexColor.Trim().TrimStart('#');
        if (h.Length != 6) return (byte[])fallback.Clone();
        byte r = Convert.ToByte(h.Substring(0, 2), 16);
        byte g = Convert.ToByte(h.Substring(2, 2), 16);
        byte b = Convert.ToByte(h.Substring(4, 2), 16);
        return [r, g, b, 0x00];
    }

    private static byte ParseAlign(string? align) => (align ?? "center").Trim().ToLowerInvariant() switch
    {
        "left" => 0x00,
        "right" => 0x02,
        _ => 0x01
    };

    private static int FindBytes(byte[] haystack, byte[] needle, int startIndex = 0)
    {
        for (int i = startIndex; i <= haystack.Length - needle.Length; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++)
            {
                if (haystack[i + j] != needle[j]) { ok = false; break; }
            }
            if (ok) return i;
        }
        return -1;
    }

    private static byte[] ReplaceRange(byte[] src, int start, int length, byte[] replacement)
    {
        var dst = new byte[src.Length - length + replacement.Length];
        Buffer.BlockCopy(src, 0, dst, 0, start);
        Buffer.BlockCopy(replacement, 0, dst, start, replacement.Length);
        Buffer.BlockCopy(src, start + length, dst, start + replacement.Length, src.Length - (start + length));
        return dst;
    }

    private (byte[] headerPrefix, byte[] bodyWithClassHdr, string clsName) LoadTemplate(string fileName)
    {
        var path = Path.IsPathRooted(fileName) ? fileName : Path.Combine(TemplatesDir, fileName);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Template prototype not found: {path}");

        var raw = File.ReadAllBytes(path);
        int cpartIdx = FindBytes(raw, CPartClassHdr);
        int cdrawIdx = FindBytes(raw, CDrawClassHdr);

        int idx;
        string cls;
        if (cdrawIdx != -1 && (cpartIdx == -1 || cdrawIdx < cpartIdx))
        {
            idx = cdrawIdx;
            cls = "CDrawObject";
        }
        else if (cpartIdx != -1)
        {
            idx = cpartIdx;
            cls = "CPartObject";
        }
        else
        {
            throw new InvalidDataException($"No CPartObject or CDrawObject class marker found in {path}");
        }

        // 2 bytes right before first object class header is object count (uint16)
        int hdrLen = idx - 2;
        var headerPrefix = new byte[hdrLen];
        Buffer.BlockCopy(raw, 0, headerPrefix, 0, hdrLen);

        var body = new byte[raw.Length - idx];
        Buffer.BlockCopy(raw, idx, body, 0, body.Length);
        return (headerPrefix, body, cls);
    }

    /// <summary>
    /// Materializes a list of declarative UI specs into a single multi-object EBClipboardObject binary stream.
    /// Zero-offset placement is guaranteed by stamping source window ID = 9999.
    /// </summary>
    public byte[] BuildClipboardBlob(IReadOnlyList<EbObjectSpec> specs, string? plcDeviceName = null, IntPtr? mainHwnd = null)
    {
        if (specs.Count == 0)
            throw new ArgumentException("At least one object spec is required.");

        var (baseHeader, _, _) = LoadTemplate("text.bin");
        var header = (byte[])baseHeader.Clone();

        // Write a fresh tick/timestamp at 0x02..0x05 AND source window ID = 9999 at 0x0E..0x0F
        // so EBPro always treats this as a brand-new cross-window paste with ZERO (+0, +0) offset!
        uint freshStamp = (uint)(Environment.TickCount ^ Random.Shared.Next());
        BitConverter.TryWriteBytes(header.AsSpan(0x02, 4), freshStamp);
        if (mainHwnd.HasValue && mainHwnd.Value != IntPtr.Zero)
        {
            BitConverter.TryWriteBytes(header.AsSpan(0x0A, 4), (uint)mainHwnd.Value.ToInt32());
        }
        BitConverter.TryWriteBytes(header.AsSpan(0x0E, 2), (ushort)9999);

        // EBPro-Muse profile overrides (opt-in via env, default = template bytes):
        // WEINTEK_MCP_HEADER_VERSION -> uint32 at 0x10 (421s templates carry 493;
        // 497s profile recorded 495), WEINTEK_MCP_MODEL_FLAG -> uint32 at 0x14
        // (profile recorded 0x002C; template value differs, offset unverified on
        // MT8106iP -- see engine/PROFILE-497S.md before enabling).
        if (uint.TryParse(Environment.GetEnvironmentVariable("WEINTEK_MCP_HEADER_VERSION"), out var hdrVer))
            BitConverter.TryWriteBytes(header.AsSpan(0x10, 4), hdrVer);
        if (uint.TryParse(Environment.GetEnvironmentVariable("WEINTEK_MCP_MODEL_FLAG"), out var modelFlag))
            BitConverter.TryWriteBytes(header.AsSpan(0x14, 4), modelFlag);

        // Compute union bounding box
        int minX = specs.Min(s => s.X);
        int minY = specs.Min(s => s.Y);
        int maxX = specs.Max(s => s.X + s.W);
        int maxY = specs.Max(s => s.Y + s.H);
        BitConverter.TryWriteBytes(header.AsSpan(0x18, 4), minX);
        BitConverter.TryWriteBytes(header.AsSpan(0x1C, 4), minY);
        BitConverter.TryWriteBytes(header.AsSpan(0x20, 4), maxX);
        BitConverter.TryWriteBytes(header.AsSpan(0x24, 4), maxY);

        var activePlc = string.IsNullOrWhiteSpace(plcDeviceName) ? DefaultPlcDevice : NormalizeDeviceName(plcDeviceName);
        header = RebuildHeaderDeviceTable(header, specs, activePlc);
        var builtItems = new List<(string cls, byte[] bodyWithHdr)>(specs.Count);

        foreach (var spec in specs)
        {
            var kind = (spec.Type ?? "rect").Trim().ToLowerInvariant();
            switch (kind)
            {
                case "rect":
                case "rectangle":
                    builtItems.Add(("CDrawObject", BuildRectBody(spec)));
                    break;

                case "text":
                case "label":
                    builtItems.Add(("CPartObject", BuildTextBody(spec, activePlc)));
                    break;

                case "bit_lamp":
                case "bitlamp":
                case "lamp":
                    builtItems.Add(("CPartObject", BuildBitLampBody(spec, activePlc)));
                    break;

                case "set_bit":
                case "setbit":
                case "button":
                    builtItems.Add(("CPartObject", BuildSetBitBody(spec, activePlc)));
                    break;

                case "toggle_switch":
                case "toggleswitch":
                case "bit_switch":
                    builtItems.Add(("CPartObject", BuildToggleSwitchBody(spec, activePlc)));
                    break;

                case "numeric":
                case "number":
                    builtItems.Add(("CPartObject", BuildNumericBody(spec, activePlc)));
                    break;

                case "func_key":
                case "funckey":
                case "nav":
                    builtItems.Add(("CPartObject", BuildFuncKeyBody(spec, activePlc)));
                    break;

                case "ascii":
                case "string":
                    builtItems.Add(("CPartObject", BuildAsciiBody(spec, activePlc)));
                    break;

                case "word_lamp":
                case "wordlamp":
                case "multi_state_lamp":
                    builtItems.Add(("CPartObject", BuildMultiStateBody(spec, activePlc, isSwitch: false)));
                    break;

                case "word_switch":
                case "wordswitch":
                case "multi_state_switch":
                    builtItems.Add(("CPartObject", BuildMultiStateBody(spec, activePlc, isSwitch: true)));
                    break;

                case "option_list":
                case "optionlist":
                case "dropdown":
                    builtItems.Add(("CPartObject", BuildOptionListBody(spec, activePlc)));
                    break;

                default:
                    throw new ArgumentException($"Unsupported object type: {spec.Type}");
            }
        }

        // Pack into strict MFC CArchive CObList format
        using var ms = new MemoryStream();
        ms.Write(header);
        Span<byte> u16 = stackalloc byte[2];
        BitConverter.TryWriteBytes(u16, (ushort)builtItems.Count);
        ms.Write(u16);

        var classTags = new Dictionary<string, ushort>();
        ushort mapCount = 1;

        foreach (var (cls, bodyWithHdr) in builtItems)
        {
            var clsHdr = cls == "CDrawObject" ? CDrawClassHdr : CPartClassHdr;
            if (!bodyWithHdr.AsSpan(0, clsHdr.Length).SequenceEqual(clsHdr))
                throw new InvalidDataException($"Body does not start with expected {cls} header.");

            if (!classTags.TryGetValue(cls, out var tag))
            {
                tag = (ushort)(0x8000 | mapCount);
                classTags[cls] = tag;
                mapCount++;
                ms.Write(clsHdr);
            }
            else
            {
                BitConverter.TryWriteBytes(u16, tag);
                ms.Write(u16);
            }

            // Object instance consumes 1 map slot in MFC CArchive
            mapCount++;
            ms.Write(bodyWithHdr, clsHdr.Length, bodyWithHdr.Length - clsHdr.Length);
        }

        return ms.ToArray();
    }

    private byte[] BuildRectBody(EbObjectSpec spec)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "rect.bin");
        var b = (byte[])body.Clone();

        // CDrawObject subtype 0x04 = true rectangle
        b[17] = 0x04;

        // Body rect @0x30
        BitConverter.TryWriteBytes(b.AsSpan(0x30, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(0x34, 4), spec.Y);
        BitConverter.TryWriteBytes(b.AsSpan(0x38, 4), spec.X + spec.W);
        BitConverter.TryWriteBytes(b.AsSpan(0x3C, 4), spec.Y + spec.H);

        // Fill flag & 3x (fillColor, borderColor)
        b[0x40] = 0x01;
        var fc = ParseColorRef(spec.FillColor, [0x15, 0x22, 0x38, 0x00]);
        var bc = ParseColorRef(spec.BorderColor ?? spec.FillColor, [0x24, 0x34, 0x4C, 0x00]);
        for (int k = 0; k < 3; k++)
        {
            Buffer.BlockCopy(fc, 0, b, 0x41 + k * 8, 4);
            Buffer.BlockCopy(bc, 0, b, 0x45 + k * 8, 4);
        }

        // Anchor origin @0x81
        BitConverter.TryWriteBytes(b.AsSpan(0x81, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(0x85, 4), spec.Y);
        return b;
    }

    private byte[] BuildTextBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "text.bin");
        var b = (byte[])body.Clone();

        // Patch description, optional enable condition & security class
        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchEnableCondition(b, 0x5C, spec, defaultPlc);
        PatchSecurityByte(b, LocatePostFlags(b) + 0x5D, spec, forceHideBit: true);

        // Patch text content ('TextPROTO_TEXT_001')
        var oldTxt = EncodeMfcUnicodeString("TextPROTO_TEXT_001");
        int ti = FindBytes(b, oldTxt);
        if (ti < 0) throw new InvalidDataException("Text placeholder not found in text.bin");
        b = ReplaceRange(b, ti, oldTxt.Length, EncodeMfcUnicodeString(spec.Text ?? ""));

        // Compute exact top-left drawing origin for alignment inside the caller's target box (spec.X/Y/W/H).
        // CRITICAL: EBPro static text (subtype 0x15) draws glyphs directly at bodyRect.(left, top) and
        // snaps (tx, ty) to bodyRect.(left, top) on paste! So placing bodyRect at (tx, ty) guarantees
        // crisp horizontal & vertical centering for every text element.
        byte align = ParseAlign(spec.Align);
        var (tx, ty, estW, estH) = ComputeTextLayout(spec.Text ?? "", spec.FontSize, spec.X, spec.Y, spec.W, spec.H, align, padX: 2);
        int boxW = Math.Max(8, (int)Math.Ceiling(estW) + 4);
        int boxH = Math.Max(10, (int)Math.Ceiling(estH) + 2);
        b = PatchBodyRect(b, 228, 145, 427, 171, tx, ty, boxW, boxH);

        // Patch font + size + position + color + align
        var oldFont = EncodeMfcUnicodeString("Bahnschrift");
        int fi = FindBytes(b, oldFont, ti);
        if (fi < 0) throw new InvalidDataException("Font placeholder not found in text.bin");
        var newFont = EncodeMfcUnicodeString(spec.Font);
        b = ReplaceRange(b, fi, oldFont.Length, newFont);

        int after = fi + newFont.Length;
        b[after] = (byte)Math.Clamp(spec.FontSize, 8, 72);
        BitConverter.TryWriteBytes(b.AsSpan(after + 1, 4), tx);
        BitConverter.TryWriteBytes(b.AsSpan(after + 5, 4), ty);
        var fg = ParseColorRef(spec.TextColor, [0xE8, 0xEE, 0xF7, 0x00]);
        Buffer.BlockCopy(fg, 0, b, after + 9, 4);
        b[after + 13] = align;

        return b;
    }

    private byte[] BuildBitLampBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "bitlamp.bin");
        var b = (byte[])body.Clone();

        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: false, keepVectorGuid: !spec.UsePicture);
        b = PatchEnableCondition(b, 0x64, spec, defaultPlc);
        PatchSecurityByte(b, LocatePostFlags(b) + 0x65, spec, forceHideBit: true);
        b = PatchBodyRect(b, 228, 145, 299, 216, spec.X, spec.Y, spec.W, spec.H);

        // Patch fill / border colors right after body rect
        b = PatchPartColors(b, spec.X, spec.Y, spec.W, spec.H,
            spec.FillColor ?? "#1B2C46",
            spec.BorderColor ?? "#24344C",
            spec.FillColor1 ?? "#26C281",
            spec.BorderColor1 ?? "#26C281");

        // Patch State 0 & State 1 labels
        string lbl0 = spec.Text ?? "";
        string lbl1 = spec.Text1 ?? lbl0;
        b = PatchStateLabels(b, lbl0, lbl1, spec.Font, spec.FontSize,
            spec.TextColor ?? "#E8EEF7",
            spec.TextColor1 ?? spec.TextColor ?? "#0B1220",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align));

        return b;
    }

    private byte[] BuildSetBitBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "setbit.bin");
        var b = (byte[])body.Clone();

        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: false, keepVectorGuid: false);
        b = PatchEnableCondition(b, 0x64, spec, defaultPlc);
        int postOffset = LocatePostFlags(b);
        if (!string.IsNullOrWhiteSpace(spec.SwitchMode))
        {
            b[postOffset + 0x0E] = EncodeSwitchMode(spec.SwitchMode, b[postOffset + 0x0E]);
        }
        if (spec.HoldTimeSec is > 0)
        {
            b[postOffset + 0x5B] = EncodeHoldTimeSec(spec.HoldTimeSec.Value);
        }
        PatchSecurityByte(b, postOffset + 0x65, spec, forceHideBit: false);
        b = PatchBodyRect(b, 228, 145, 347, 179, spec.X, spec.Y, spec.W, spec.H);

        string lbl0 = spec.Text ?? "";
        string lbl1 = spec.Text1 ?? lbl0;
        b = PatchStateLabels(b, lbl0, lbl1, spec.Font, spec.FontSize,
            spec.TextColor ?? "#3FC1F0",
            spec.TextColor1 ?? spec.TextColor ?? "#3FC1F0",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align));

        return b;
    }

    private byte[] BuildToggleSwitchBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "toggleswitch.bin");
        var b = (byte[])body.Clone();

        b = PatchPartDescription(b, spec.Description ?? "");
        // 1) Patch Read address (dev1 / meta23[20] / addr0)
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: false, keepVectorGuid: !spec.UsePicture);

        // 2) Patch Write address (dev0 / meta23[21] / addr1)
        bool separateWrite = !string.IsNullOrWhiteSpace(spec.WriteAddress);
        string writeAddr = separateWrite ? spec.WriteAddress!.Trim() : (spec.Address ?? "0");
        string writeAddrType = (separateWrite ? (spec.WriteAddrType ?? "") : (spec.AddrType ?? "")).Trim().ToUpperInvariant();
        string writeDev = NormalizeDeviceName(separateWrite ? (spec.WriteDevice ?? spec.Device) : spec.Device);
        bool writeSym = writeAddrType is "SYMBOL" or "BOOL"
            || (!string.IsNullOrEmpty(writeAddr) && !writeAddr.All(char.IsDigit) && writeAddrType is "");
        if (string.IsNullOrEmpty(writeDev))
            writeDev = writeSym ? defaultPlc : LocalHmiDevice;
        byte writeCode = LsAddrTypeCode(writeAddrType) is byte lsWrite && IsLsDevice(writeDev)
            ? lsWrite
            : writeSym ? (byte)0xC1 : (writeAddrType switch { "LB" => (byte)0x00, _ => (byte)0x00 });

        b = PatchSlot0WriteAddress(b, writeDev, writeCode, writeAddr);

        // 3) Patch optional Security Enable Condition (dev2 / meta23[22] / addr2 / post+0x64)
        b = PatchEnableCondition(b, 0x64, spec, defaultPlc);

        // 4) Patch switchMode (post+0x0E), separateWrite flag (post+0x7E: 1=same, 2=separate), holdTimeSec (post+0x5B), security (post+0x65)
        int postOffset = LocatePostFlags(b);
        b[postOffset + 0x0E] = EncodeSwitchMode(spec.SwitchMode ?? "toggle", 0x02);
        b[postOffset + 0x7E] = separateWrite ? (byte)0x02 : (byte)0x01;
        if (spec.HoldTimeSec is > 0)
            b[postOffset + 0x5B] = EncodeHoldTimeSec(spec.HoldTimeSec.Value);
        PatchSecurityByte(b, postOffset + 0x65, spec, forceHideBit: false);

        // 5) Patch rect (prototype 100,100,240,144), State 0/1 fill & border colors, and State 0/1 labels
        b = PatchBodyRect(b, 100, 100, 240, 144, spec.X, spec.Y, spec.W, spec.H);
        b = PatchPartColors(b, spec.X, spec.Y, spec.W, spec.H,
            spec.FillColor ?? "#1B2C46",
            spec.BorderColor ?? "#24344C",
            spec.FillColor1 ?? "#12382B",
            spec.BorderColor1 ?? "#26C281");

        string lbl0 = spec.Text ?? "";
        string lbl1 = spec.Text1 ?? lbl0;
        b = PatchStateLabels(b, lbl0, lbl1, spec.Font, spec.FontSize,
            spec.TextColor ?? "#E8EEF7",
            spec.TextColor1 ?? spec.TextColor ?? "#26C281",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align));

        return b;
    }

    private static byte EncodeSwitchMode(string? mode, byte fallback) => (mode ?? "").Trim().ToLowerInvariant() switch
    {
        "on" or "set_on" => 0x00,
        "off" or "set_off" => 0x01,
        "toggle" => 0x02,
        "momentary" => 0x03,
        _ => fallback
    };

    private static string DecodeSwitchMode(byte code) => code switch
    {
        0x00 => "on",
        0x01 => "off",
        0x02 => "toggle",
        0x03 => "momentary",
        _ => $"0x{code:X2}"
    };

    private static byte EncodeHoldTimeSec(double sec) => sec < 1.0
        ? unchecked((byte)(Math.Clamp((int)Math.Round(sec * 10.0), 1, 9) - 10))
        : (byte)Math.Clamp((int)Math.Round(sec), 1, 60);

    private static double? DecodeHoldTimeSec(byte raw)
    {
        if (raw == 0) return null;
        if (raw >= 0xF7) return Math.Round((unchecked((sbyte)raw) + 10) / 10.0, 1);
        return raw;
    }

    private byte[] BuildNumericBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? (spec.ReadOnly ? "numeric_ro.bin" : "numeric.bin"));
        var b = (byte[])body.Clone();

        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: true, keepVectorGuid: false, out bool isKvxSym, out string kvxType);
        b = PatchEnableCondition(b, 0x5C, spec, defaultPlc);

        // Patch numeric data format, word length, digits & decimals in post-section
        // Verified live via EBPro captures (numeric_kvx_int/uint/dint/udint/real/real_d2.bin):
        //   post+0x003 : word count (0x01 = 16-bit, 0x02 = 32-bit)
        //   post+0x0AD : data format (0x06=16U, 0x07=16S, 0x08=32U, 0x09=32S, 0x0A=32Float)
        //   post+0x0AF : integer digits (default 4)
        //   post+0x0B0 : decimal digits (default 0, 2 for REAL)
        //   post+0x13D : 0x08 for bound KV-X symbolic numeric
        int postOffset = LocatePostFlags(b);
        PatchSecurityByte(b, postOffset + 0x5D, spec, forceHideBit: spec.ReadOnly);
        int intDigits = Math.Clamp(spec.Digits ?? 4, 1, 10);
        int decDigits = Math.Clamp(spec.Decimals ?? (isKvxSym && kvxType == "REAL" ? 2 : 0), 0, 6);

        if (isKvxSym)
        {
            (byte wordLen, byte fmtCode) = kvxType switch
            {
                "UINT" => ((byte)0x01, (byte)0x06),
                "INT" => ((byte)0x01, (byte)0x07),
                "UDINT" => ((byte)0x02, (byte)0x08),
                "DINT" => ((byte)0x02, (byte)0x09),
                "REAL" => ((byte)0x02, (byte)0x0A),
                _ => ((byte)0x01, (byte)0x07)
            };
            b[postOffset + 0x003] = wordLen;
            b[postOffset + 0x0AD] = fmtCode;
            b[postOffset + 0x13D] = 0x08;
        }
        b[postOffset + 0x0AF] = (byte)intDigits;
        b[postOffset + 0x0B0] = (byte)decDigits;
        // Optional linear interpolation scaling & limits (verified live via diag_scale_tmo.bin):
        //   post+0x0AE : scaleMode (0=None, 1=Linear interpolation / 内插法)
        //   post+0x0B1 : devMin   (IEEE 754 double)
        //   post+0x0B9 : devMax   (IEEE 754 double)
        //   post+0x0C1 : scaleMin (IEEE 754 double)
        //   post+0x0C9 : scaleMax (IEEE 754 double)
        if (spec.ScaleMode.HasValue)
            b[postOffset + 0x0AE] = (byte)Math.Clamp(spec.ScaleMode.Value, 0, 2);
        if (spec.DevMin.HasValue)
            BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x0B1, 8), spec.DevMin.Value);
        if (spec.DevMax.HasValue)
            BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x0B9, 8), spec.DevMax.Value);
        if (spec.ScaleMin.HasValue)
            BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x0C1, 8), spec.ScaleMin.Value);
        if (spec.ScaleMax.HasValue)
            BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x0C9, 8), spec.ScaleMax.Value);

        // Optional dynamic upper/lower limits (动态限制, verified live via diag_dyn_base vs diag_dyn_kvx_real):
        //   dev0 (header device slot 0) : dynamic limit device name ("Local HMI" or "KEYENCE KV-8000/KV-X")
        //   post+0x009                  : 0x01 = constant limits, 0x00 = dynamic limits
        //   post+0x0D1                  : devTypeCode(1B) + CString(limitAddress) + wordLen(1B)
        if (spec.DynamicLimit && !string.IsNullOrWhiteSpace(spec.LimitAddress))
        {
            string limDev = string.IsNullOrWhiteSpace(spec.LimitDevice) ? (spec.Device ?? defaultPlc) : spec.LimitDevice!;
            bool limLocal = limDev.Equals("Local HMI", StringComparison.OrdinalIgnoreCase);
            string limType = (spec.LimitAddrType ?? (limLocal ? "LW" : kvxType)).Trim().ToUpperInvariant();
            byte limCode;
            byte limWords;
            if (limLocal)
            {
                limCode = limType switch { "RW" => (byte)0x09, "RW_A" => (byte)0x0A, _ => (byte)0x08 };
                limWords = (isKvxSym && (kvxType is "REAL" or "DINT" or "UDINT")) ? (byte)0x02 : (byte)0x01;
            }
            else
            {
                (limCode, limWords) = limType switch
                {
                    "UINT"  => ((byte)0x0B, (byte)0x01),
                    "INT"   => ((byte)0xC3, (byte)0x01),
                    "UDINT" => ((byte)0x06, (byte)0x02),
                    "DINT"  => ((byte)0xC4, (byte)0x02),
                    "REAL"  => ((byte)0xCA, (byte)0x02),
                    _       => ((byte)0xCA, (byte)0x02)
                };
            }

            // 1) Patch header dev0 (dynamic limit device name) and recompute postOffset
            int hdrPos = CPartClassHdr.Length + 1;
            (_, hdrPos) = ReadMfcUnicodeString(b, hdrPos); // skip description
            hdrPos += 12; // hdr12 -> dev0Start
            (_, int dev0End) = ReadMfcUnicodeString(b, hdrPos);
            b = ReplaceRange(b, hdrPos, dev0End - hdrPos, EncodeMfcUnicodeString(limDev));
            postOffset = LocatePostFlags(b);

            // 2) Enable dynamic limit flag at post+0x009
            b[postOffset + 0x009] = 0x00;

            // 3) Patch [devTypeCode(1B) + CString("0") + wordLen(1B)] right after scaleMax at post+0x0D1
            int dynSlot = postOffset + 0x0D1;
            var oldDynAddr = EncodeMfcUnicodeString("0");
            if (dynSlot + 1 + oldDynAddr.Length + 1 <= b.Length
                && b.AsSpan(dynSlot + 1, oldDynAddr.Length).SequenceEqual(oldDynAddr))
            {
                var newDynAddr = EncodeMfcUnicodeString(spec.LimitAddress.Trim());
                var repl = new byte[1 + newDynAddr.Length + 1];
                repl[0] = limCode;
                Buffer.BlockCopy(newDynAddr, 0, repl, 1, newDynAddr.Length);
                repl[1 + newDynAddr.Length] = limWords;
                b = ReplaceRange(b, dynSlot, 1 + oldDynAddr.Length + 1, repl);
            }
        }

        int ri = FindRect(b, 228, 145, 307, 184);
        if (ri < 0) throw new InvalidDataException("Body rect not found in numeric.bin");

        BitConverter.TryWriteBytes(b.AsSpan(ri, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 4, 4), spec.Y);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 8, 4), spec.X + spec.W);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 12, 4), spec.Y + spec.H);

        // Seamless dark background & border
        var fc = ParseColorRef(spec.FillColor, [0x15, 0x22, 0x38, 0x00]);
        var bc = ParseColorRef(spec.BorderColor ?? spec.FillColor, [0x15, 0x22, 0x38, 0x00]);
        for (int k = 0; k < 3; k++)
        {
            Buffer.BlockCopy(fc, 0, b, ri + 17 + k * 8, 4);
            Buffer.BlockCopy(bc, 0, b, ri + 21 + k * 8, 4);
        }
        // Secondary numeric background block at ri + 0x30
        Buffer.BlockCopy(fc, 0, b, ri + 0x30, 4);

        // Patch preview mask string ("####" -> e.g. "####.##") before font marker
        string maskStr = new string('#', intDigits) + (decDigits > 0 ? "." + new string('#', decDigits) : "");
        var oldMask = EncodeMfcUnicodeString("####");
        int mi = FindBytes(b, oldMask, ri);
        if (mi >= 0 && maskStr != "####")
        {
            b = ReplaceRange(b, mi, oldMask.Length, EncodeMfcUnicodeString(maskStr));
        }

        // Patch numeric display font ('Arial') + size + pos + color + align
        // Numeric digits render sharpest and most universally in Arial across all EBPro/HMI targets.
        var oldFont = EncodeMfcUnicodeString("Arial");
        int fi = FindBytes(b, oldFont, ri);
        if (fi < 0) throw new InvalidDataException("Arial font marker not found in numeric.bin");
        string numFont = string.IsNullOrWhiteSpace(spec.Font) || spec.Font is "黑体" or "Microsoft YaHei" ? "Arial" : spec.Font;
        var newFont = EncodeMfcUnicodeString(numFont);
        b = ReplaceRange(b, fi, oldFont.Length, newFont);

        int after = fi + newFont.Length;
        int fontSize = Math.Clamp(spec.FontSize, 8, 72);
        b[after] = (byte)fontSize;
        byte align = ParseAlign(spec.Align);
        // CRITICAL: (tx, ty) is TOP-LEFT origin of maskStr in EBPro. Using spec.X + spec.W/2
        // pushed '####' past the right edge and caused EBPro OnPaste to stretch the box width!
        var (tx, ty) = ComputeTextOrigin(maskStr, fontSize, spec.X, spec.Y, spec.W, spec.H, align, padX: 4);
        BitConverter.TryWriteBytes(b.AsSpan(after + 1, 4), tx);
        BitConverter.TryWriteBytes(b.AsSpan(after + 5, 4), ty);
        var fg = ParseColorRef(spec.TextColor, [0x3F, 0xC1, 0xF0, 0x00]);
        Buffer.BlockCopy(fg, 0, b, after + 9, 4);
        b[after + 13] = align;

        return b;
    }

    private byte[] BuildAsciiBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? (spec.ReadOnly ? "ascii_ro.bin" : "ascii_rw.bin"));
        var b = (byte[])body.Clone();

        // 1) Patch description
        b = PatchPartDescription(b, spec.Description ?? "");

        // 2) Locate 3 device strings starting from first "Local HMI" (handles optional label-lib prefix after desc)
        var lhMarker = EncodeMfcUnicodeString(LocalHmiDevice);
        int dev0Start = FindBytes(b, lhMarker, CPartClassHdr.Length + 1);
        if (dev0Start < 0) throw new InvalidDataException("Device header not found in ascii template.");
        (_, int dev1Start) = ReadMfcUnicodeString(b, dev0Start);
        (_, int dev2Start) = ReadMfcUnicodeString(b, dev1Start);

        string device = string.IsNullOrWhiteSpace(spec.Device) ? defaultPlc : NormalizeDeviceName(spec.Device);
        bool isLocal = device.Equals(LocalHmiDevice, StringComparison.OrdinalIgnoreCase);
        string addr = spec.Address ?? "0";
        byte devCode = isLocal ? (byte)0x08 : (byte)0xD4; // 0x08=LW, 0xD4=Symbolic STRING (KV-X / OMRON NJ-NX)

        // Replace dev1 (PLC/HMI device)
        var newDev1 = EncodeMfcUnicodeString(device);
        b = ReplaceRange(b, dev1Start, dev2Start - dev1Start, newDev1);

        // Recompute meta23 & addr0 after dev1 replacement
        dev2Start = dev1Start + newDev1.Length;
        (_, int metaStart) = ReadMfcUnicodeString(b, dev2Start);
        b[metaStart + 20] = devCode;

        int addr0Start = metaStart + 23;
        (_, int addr1Start) = ReadMfcUnicodeString(b, addr0Start);
        var newAddr0 = EncodeMfcUnicodeString(addr);
        b = ReplaceRange(b, addr0Start, addr1Start - addr0Start, newAddr0);

        // Locate postOffset right after 3 addrs
        int pos = addr0Start + newAddr0.Length;
        (_, pos) = ReadMfcUnicodeString(b, pos); // addr1
        (_, pos) = ReadMfcUnicodeString(b, pos); // addr2
        int postOffset = pos;

        // 3) Address word length at post+0x003 (uint16 LE, default 10 words = 20 bytes = KV-X STRING[20]).
        //    Verified live via EBPro binary diff (rw_len1 vs rw_len10 vs rw_len12):
        //    post+0x003 changes 0x01 -> 0x0A -> 0x0C and drives EBPro's "地址 -> 长度" & "读取 -> N 字";
        //    post+0x055 is NOT word length (stays 0x0A regardless of length) so leave template byte intact.
        int words = Math.Clamp(spec.WordCount ?? 10, 1, 255);
        BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x003, 2), (ushort)words);

        // 3b) Optional security enable condition (post+0x59 + dev2/meta23[22]/addr2)
        b = PatchEnableCondition(b, 0x59, spec, defaultPlc);
        // Recompute postOffset after optional enable-condition replacement
        {
            int p2 = CPartClassHdr.Length + 1;
            (_, p2) = ReadMfcUnicodeString(b, p2);
            p2 = FindFirstCString(b, p2 + 12);
            for (int k = 0; k < 3; k++) (_, p2) = ReadMfcUnicodeString(b, p2);
            p2 += 23;
            for (int k = 0; k < 3; k++) (_, p2) = ReadMfcUnicodeString(b, p2);
            postOffset = p2;
        }

        // 4) Security class at post+0x5A (class) and post+0x5B (0x40=hide, 0x20=popup).
        //    Always clear to 0x00/0x00 when SecurityClass is omitted so ascii_ro.bin template's
        //    default Class B / Hide bits do not leak into unrestricted read-only displays!
        b[postOffset + 0x5A] = 0x00;
        b[postOffset + 0x5B] = 0x00;
        if (!string.IsNullOrWhiteSpace(spec.SecurityClass))
        {
            byte cls = ParseSecurityClass(spec.SecurityClass);
            if (cls != 0)
            {
                bool hide = spec.ReadOnly || spec.HideWhenNoAuth;
                bool popup = spec.PopupWhenNoAuth ?? true;
                b[postOffset + 0x5A] = cls;
                b[postOffset + 0x5B] = (byte)((hide ? 0x40 : 0x00) | (popup ? 0x20 : 0x00));
            }
        }

        // 5) Patch body rect (281, 157, 360, 196)
        int ri = FindRect(b, 281, 157, 360, 196);
        if (ri < 0) throw new InvalidDataException("Body rect not found in ascii template.");
        BitConverter.TryWriteBytes(b.AsSpan(ri, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 4, 4), spec.Y);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 8, 4), spec.X + spec.W);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 12, 4), spec.Y + spec.H);

        // 6) Patch preview text ("AA") & font ("Bahnschrift" -> "黑体") + size + pos + color + align
        string preview = string.IsNullOrWhiteSpace(spec.Text) ? "ABCD" : spec.Text!;
        var oldPrev = EncodeMfcUnicodeString("AA");
        int pi = FindBytes(b, oldPrev, ri);
        if (pi >= 0)
            b = ReplaceRange(b, pi, oldPrev.Length, EncodeMfcUnicodeString(preview));

        var oldFont = EncodeMfcUnicodeString("Bahnschrift");
        int fi = FindBytes(b, oldFont, ri);
        if (fi < 0) throw new InvalidDataException("Bahnschrift font marker not found in ascii template.");
        string fontName = string.IsNullOrWhiteSpace(spec.Font) ? "黑体" : spec.Font;
        var newFont = EncodeMfcUnicodeString(fontName);
        b = ReplaceRange(b, fi, oldFont.Length, newFont);

        int after = fi + newFont.Length;
        int fontSize = Math.Clamp(spec.FontSize, 8, 72);
        b[after] = (byte)fontSize;
        byte align = ParseAlign(spec.Align);
        var (tx, ty) = ComputeTextOrigin(preview, fontSize, spec.X, spec.Y, spec.W, spec.H, align, padX: 6);
        BitConverter.TryWriteBytes(b.AsSpan(after + 1, 4), tx);
        BitConverter.TryWriteBytes(b.AsSpan(after + 5, 4), ty);
        var fg = ParseColorRef(spec.TextColor, [0xE8, 0xEE, 0xF7, 0x00]);
        Buffer.BlockCopy(fg, 0, b, after + 9, 4);
        b[after + 13] = align;

        return b;
    }

    private byte[] BuildFuncKeyBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "funckey.bin");
        var b = (byte[])body.Clone();

        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchEnableCondition(b, 0x64, spec, defaultPlc);

        // Enable text label flag (post[6] = 1)
        int postOffset = LocatePostFlags(b);
        b[postOffset + 6] = 0x01;
        PatchSecurityByte(b, postOffset + 0x65, spec, forceHideBit: false);

        // Function key mode at postOffset + 0x8D (verified live: 0=change, 1=common, 2=popup, 3=close, 4=back)
        if (!string.IsNullOrWhiteSpace(spec.FuncMode))
        {
            int modeOff = postOffset + 0x8D;
            if (modeOff < b.Length)
            {
                b[modeOff] = spec.FuncMode.Trim().ToLowerInvariant() switch
                {
                    "change" or "base" => 0x00,
                    "common"           => 0x01,
                    "popup"            => 0x02,
                    "close"            => 0x03,
                    "back" or "prev"   => 0x04,
                    _                  => b[modeOff]
                };
            }
        }

        // Target window ID (verified live in funckey.bin & gui_e30 simulator:
        // body 0x0132 = postOffset(0xA3) + 0x8F, uint16 default 50 = 0x0032 [Keypad 1 - Integer])
        if (spec.TargetWindow.HasValue)
        {
            int winOff = postOffset + 0x8F;
            if (winOff + 2 <= b.Length && BitConverter.ToUInt16(b, winOff) == 50)
            {
                BitConverter.TryWriteBytes(b.AsSpan(winOff, 2), (ushort)spec.TargetWindow.Value);
            }
        }

        b = PatchBodyRect(b, 228, 145, 334, 195, spec.X, spec.Y, spec.W, spec.H);

        // Clear 16-byte default button bitmap GUID so func_key renders as pure flat transparent hotzone
        if (!spec.UsePicture)
        {
            byte[] defaultFkGuid = [0x4E, 0xF6, 0x03, 0xBE, 0xBA, 0xBC, 0x54, 0x0D, 0x9A, 0x9D, 0x87, 0xD2, 0x1D, 0x71, 0x83, 0x41];
            int gi = FindBytes(b, defaultFkGuid);
            if (gi >= 0) Array.Clear(b, gi, 16);
        }

        string lbl = spec.Text ?? "";
        b = PatchStateLabels(b, lbl, lbl, spec.Font, spec.FontSize,
            spec.TextColor ?? "#8497B0",
            spec.TextColor1 ?? "#3FC1F0",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align));

        return b;
    }

    private byte[] BuildMultiStateBody(EbObjectSpec spec, string defaultPlc, bool isSwitch)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? (isSwitch ? "wordswitch.bin" : "wordlamp.bin"));
        var b = (byte[])body.Clone();

        var states = (spec.States is { Count: >= 2 })
            ? spec.States.Take(64).ToList()
            : [spec.Text ?? "State 0", spec.Text1 ?? spec.Text ?? "State 1"];
        int stateCount = states.Count;
        int extra = (stateCount - 2) * 6;

        // 1) Description & Read word address (dev1 / meta23[20] / addr0)
        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: true, keepVectorGuid: false, out bool isSym, out string wordType);

        // 2) Optional separate Write word address for word_switch (dev0 / meta23[21] / addr1)
        bool separateWrite = isSwitch && !string.IsNullOrWhiteSpace(spec.WriteAddress);
        if (isSwitch)
        {
            string writeAddr = separateWrite ? spec.WriteAddress!.Trim() : (spec.Address ?? "0");
            string writeAddrType = (separateWrite ? (spec.WriteAddrType ?? "") : (spec.AddrType ?? "")).Trim().ToUpperInvariant();
            string writeDev = NormalizeDeviceName(separateWrite ? (spec.WriteDevice ?? spec.Device) : spec.Device);
            bool writeSym = writeAddrType is "SYMBOL" or "INT" or "UINT" or "DINT" or "UDINT" or "SINT"
                || (!string.IsNullOrEmpty(writeAddr) && !writeAddr.All(char.IsDigit) && writeAddrType is "");
            if (string.IsNullOrEmpty(writeDev))
                writeDev = writeSym ? defaultPlc : LocalHmiDevice;
            byte writeCode = LsAddrTypeCode(writeAddrType) is byte lsWordWrite && IsLsDevice(writeDev)
                ? lsWordWrite
                : writeSym
                ? InferKvxWordType(writeAddrType, writeAddr) switch
                {
                    "SINT"  => (byte)0xC2,
                    "UINT"  => (byte)0x0B,
                    "INT"   => (byte)0xC3,
                    "UDINT" => (byte)0x06,
                    "DINT"  => (byte)0xC4,
                    _       => (byte)0x0B
                }
                : (writeAddrType switch { "RW" => (byte)0x09, "RW_A" => (byte)0x0A, _ => (byte)0x08 });
            b = PatchSlot0WriteAddress(b, writeDev, writeCode, writeAddr);
        }

        // 3) Resize state flag table at post+0x10..post+0x14+28 (template has 4 states = 16 + 12 = 28 bytes)
        int postOffset = LocatePostFlags(b);
        if (isSym && wordType is "DINT" or "UDINT")
            b[postOffset + 0x03] = 0x02; // 32-bit word length
        b[postOffset + 0x06] = 0x01; // Enable text label
        BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x10, 2), (ushort)stateCount);
        b = ReplaceRange(b, postOffset + 0x14, 28, BuildStateFlagsTable(stateCount));

        // 4) Security enable condition (post+0x64+extra), security class (post+0x65+extra), holdTimeSec & separateWrite
        b = PatchEnableCondition(b, 0x64 + extra, spec, defaultPlc);
        postOffset = LocatePostFlags(b);
        PatchSecurityByte(b, postOffset + 0x65 + extra, spec, forceHideBit: !isSwitch);
        if (isSwitch)
        {
            if (spec.HoldTimeSec is > 0)
                b[postOffset + 0x5B + extra] = EncodeHoldTimeSec(spec.HoldTimeSec.Value);
            b[postOffset + 0x7E + extra] = separateWrite ? (byte)0x02 : (byte)0x01;
        }

        // 5) Patch second stateCount at (ri - 0x1A), bodyRect (template prototype 100,100,240,144), fill colors & 512 anchor points
        int ri = FindRect(b, 100, 100, 240, 144);
        if (ri < 0) throw new InvalidDataException("Body rect not found in multi-state template.");
        BitConverter.TryWriteBytes(b.AsSpan(ri - 0x1A, 4), (uint)stateCount);
        BitConverter.TryWriteBytes(b.AsSpan(ri, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 4, 4), spec.Y);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 8, 4), spec.X + spec.W);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 12, 4), spec.Y + spec.H);
        b[ri + 16] = 0x01;
        b = PatchPartColors(b, spec.X, spec.Y, spec.W, spec.H,
            spec.FillColor ?? "#1B2C46",
            spec.BorderColor ?? "#3FC1F0",
            spec.FillColor1 ?? "#12382B",
            spec.BorderColor1 ?? "#26C281");

        // 6) Replace state label block [ri+0x3F .. guidPos] with N state labels
        byte[] oldAnchorHdr = new byte[10];
        oldAnchorHdr[0] = 0x02;
        BitConverter.TryWriteBytes(oldAnchorHdr.AsSpan(1, 4), 100);
        BitConverter.TryWriteBytes(oldAnchorHdr.AsSpan(5, 4), 100);
        oldAnchorHdr[9] = 0x00;

        int ah = FindBytes(b, oldAnchorHdr, ri);
        if (ah < 0) throw new InvalidDataException("Anchor table not found in multi-state template.");
        int guidPos = ah - 37;
        int labelStart = ri + 0x3F;
        byte[] newLabels = BuildMultiStateLabelsBlock(states, spec.StateTextColors, spec.Font, spec.FontSize,
            spec.TextColor ?? "#E8EEF7", spec.TextColor1 ?? "#26C281",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align));
        b = ReplaceRange(b, labelStart, guidPos - labelStart, newLabels);

        // 7) Update 512 anchor points (100,100,0) -> (spec.X, spec.Y, 0) & rebuild state color-index trailer
        ah = labelStart + newLabels.Length + 37;
        UpdateAnchorTable512(b, ah, spec.X, spec.Y);
        int trailerStart = ah + 1 + 512 * 9;
        byte[] newTrailer = BuildMultiStateColorIndexTrailer(stateCount);
        b = ReplaceRange(b, trailerStart, b.Length - trailerStart, newTrailer);

        return b;
    }

    private byte[] BuildOptionListBody(EbObjectSpec spec, string defaultPlc)
    {
        var (_, body, _) = LoadTemplate(spec.Template ?? "optionlist.bin");
        var b = (byte[])body.Clone();

        var items = (spec.Items is { Count: >= 1 })
            ? spec.Items.Take(64).ToList()
            : ["Option 0", "Option 1"];
        // EBPro OptionList always appends 1 trailing "(error)" state: totalStates = items.Count + 1
        int totalStates = items.Count + 1;
        int extra = (totalStates - 2) * 6;

        // 1) Description & monitored word address
        b = PatchPartDescription(b, spec.Description ?? "");
        b = PatchPartAddress(b, spec, defaultPlc, isWordDefault: true, keepVectorGuid: false, out bool isSym, out string wordType);

        // 2) List style (post+0x07: 0x09=dropdown, 0x08=list), totalStates (post+0x10), state flags (post+0x14, template=16B)
        int postOffset = LocatePostFlags(b);
        if (isSym && wordType is "DINT" or "UDINT")
            b[postOffset + 0x03] = 0x02;
        bool isListMode = string.Equals(spec.ListStyle?.Trim(), "list", StringComparison.OrdinalIgnoreCase);
        b[postOffset + 0x07] = isListMode ? (byte)0x08 : (byte)0x09;
        BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0x10, 2), (ushort)totalStates);
        b = ReplaceRange(b, postOffset + 0x14, 16, BuildStateFlagsTable(totalStates));

        // 3) Security enable condition (post+0x64+extra), security class (post+0x65+extra), bgColor (post+0x69+extra), tail count (post+0xC6+extra)
        b = PatchEnableCondition(b, 0x64 + extra, spec, defaultPlc);
        postOffset = LocatePostFlags(b);
        PatchSecurityByte(b, postOffset + 0x65 + extra, spec, forceHideBit: false);
        var bg = ParseColorRef(spec.BgColor ?? spec.FillColor, [0x0F, 0x1B, 0x2D, 0x00]);
        Buffer.BlockCopy(bg, 0, b, postOffset + 0x69 + extra, 4);
        BitConverter.TryWriteBytes(b.AsSpan(postOffset + 0xC6 + extra, 4), (uint)totalStates);

        // 4) Patch bodyRect (template prototype 100,100,300,144)
        int ri = FindRect(b, 100, 100, 300, 144);
        if (ri < 0) throw new InvalidDataException("Body rect not found in optionlist.bin.");
        BitConverter.TryWriteBytes(b.AsSpan(ri, 4), spec.X);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 4, 4), spec.Y);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 8, 4), spec.X + spec.W);
        BitConverter.TryWriteBytes(b.AsSpan(ri + 12, 4), spec.Y + spec.H);

        // 5) Replace state label block [ri+0x3F .. guidPos] with items + trailing empty error state
        byte[] oldAnchorHdr = new byte[10];
        oldAnchorHdr[0] = 0x02;
        BitConverter.TryWriteBytes(oldAnchorHdr.AsSpan(1, 4), 100);
        BitConverter.TryWriteBytes(oldAnchorHdr.AsSpan(5, 4), 100);
        oldAnchorHdr[9] = 0x00;

        int ah = FindBytes(b, oldAnchorHdr, ri);
        if (ah < 0) throw new InvalidDataException("Anchor table not found in optionlist.bin.");
        int guidPos = ah - 37;
        int labelStart = ri + 0x3F;

        var allLabels = new List<string>(items) { "" }; // last slot = error state
        byte[] newLabels = BuildMultiStateLabelsBlock(allLabels, null, spec.Font, spec.FontSize,
            spec.TextColor ?? "#E8EEF7", spec.TextColor ?? "#E8EEF7",
            spec.X, spec.Y, spec.W, spec.H, ParseAlign(spec.Align ?? "left"));
        b = ReplaceRange(b, labelStart, guidPos - labelStart, newLabels);

        // 6) Update 512 anchor points
        ah = labelStart + newLabels.Length + 37;
        UpdateAnchorTable512(b, ah, spec.X, spec.Y);

        return b;
    }

    private static byte[] BuildStateFlagsTable(int stateCount)
    {
        using var ms = new MemoryStream();
        byte[] s01 = [0x01, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00];
        byte[] s2n = [0x01, 0x00, 0x00, 0x01, 0x00, 0x02];
        for (int k = 0; k < stateCount; k++)
            ms.Write(k < 2 ? s01 : s2n);
        return ms.ToArray();
    }

    private static byte[] BuildMultiStateLabelsBlock(
        List<string> labels, List<string>? stateColors, string font, int fontSize,
        string defaultColor0, string defaultColor1, int x, int y, int w, int h, byte align)
    {
        using var ms = new MemoryStream();
        int sz = Math.Clamp(fontSize, 8, 72);
        byte[] fontBytes = EncodeMfcUnicodeString(string.IsNullOrWhiteSpace(font) ? "黑体" : font);
        Span<byte> i32 = stackalloc byte[4];

        for (int k = 0; k < labels.Count; k++)
        {
            string lbl = labels[k] ?? "";
            ms.Write(EncodeMfcUnicodeString(lbl));
            ms.Write(fontBytes);
            ms.WriteByte((byte)sz);
            var (tx, ty) = ComputeTextOrigin(lbl, sz, x, y, w, h, align, padX: 6);
            BitConverter.TryWriteBytes(i32, tx); ms.Write(i32);
            BitConverter.TryWriteBytes(i32, ty); ms.Write(i32);
            string? cHex = (stateColors != null && k < stateColors.Count && !string.IsNullOrWhiteSpace(stateColors[k]))
                ? stateColors[k]
                : (k == 1 ? defaultColor1 : defaultColor0);
            ms.Write(ParseColorRef(cHex, [0xE8, 0xEE, 0xF7, 0x00]));
            ms.WriteByte(align);
            ms.WriteByte(0x00);
            ms.WriteByte(k < 2 ? (byte)0x00 : (byte)0x10);
        }
        return ms.ToArray();
    }

    private static void UpdateAnchorTable512(byte[] body, int anchorHdrPos, int newX, int newY)
    {
        for (int k = 0; k < 512; k++)
        {
            int p = anchorHdrPos + 1 + k * 9;
            if (p + 9 > body.Length) break;
            BitConverter.TryWriteBytes(body.AsSpan(p, 4), newX);
            BitConverter.TryWriteBytes(body.AsSpan(p + 4, 4), newY);
            body[p + 8] = 0x00;
        }
    }

    private static byte[] BuildMultiStateColorIndexTrailer(int stateCount)
    {
        int entries = stateCount * 24;
        using var ms = new MemoryStream(13 + entries * 8);
        ms.WriteByte(0x01);
        Span<byte> u32 = stackalloc byte[4];
        foreach (byte layerFlag in new byte[] { 0x01, 0x04 })
        {
            ms.WriteByte(0x01);
            ms.WriteByte(0x00);
            BitConverter.TryWriteBytes(u32, (uint)entries);
            ms.Write(u32);
            for (int st = 0; st < stateCount; st++)
            {
                for (int idx = 0; idx < 24; idx++)
                {
                    ms.WriteByte((byte)(st & 0xFF));
                    ms.WriteByte((byte)((st >> 8) & 0xFF));
                    ms.WriteByte((byte)idx);
                    ms.WriteByte(idx < 8 ? layerFlag : (byte)0x20);
                }
            }
        }
        return ms.ToArray();
    }

    private static byte[] PatchPartDescription(byte[] body, string desc)
    {
        // CPartClassHdr (17 bytes) + 1 byte subtype = offset 18 is description CStr
        int descOff = CPartClassHdr.Length + 1;
        var (_, nextOff) = ReadMfcUnicodeString(body, descOff);
        return ReplaceRange(body, descOff, nextOff - descOff, EncodeMfcUnicodeString(desc));
    }

    private static byte[] PatchPartAddress(byte[] body, EbObjectSpec spec, string defaultPlc, bool isWordDefault, bool keepVectorGuid)
        => PatchPartAddress(body, spec, defaultPlc, isWordDefault, keepVectorGuid, out _, out _);

    private static string InferKvxWordType(string addrType, string address)
    {
        if (addrType is "SINT" or "UINT" or "INT" or "UDINT" or "DINT" or "REAL" or "LREAL")
            return addrType;

        // Extract leaf identifier (strip VAR://, after last '.', strip array index & g_/l_ prefix)
        string leaf = address ?? "";
        if (leaf.StartsWith("VAR://", StringComparison.OrdinalIgnoreCase))
            leaf = leaf[6..];
        int dot = leaf.LastIndexOf('.');
        if (dot >= 0) leaf = leaf[(dot + 1)..];
        int br = leaf.IndexOf('[');
        if (br >= 0) leaf = leaf[..br];
        if (leaf.StartsWith("g_", StringComparison.Ordinal) || leaf.StartsWith("l_", StringComparison.Ordinal))
            leaf = leaf[2..];

        static bool IsBoundary(char c) => char.IsUpper(c) || c > 127 || c == '_';

        if (leaf.Length >= 3 && leaf.StartsWith("di", StringComparison.Ordinal) && IsBoundary(leaf[2])) return "DINT";
        if (leaf.Length >= 3 && leaf.StartsWith("ud", StringComparison.Ordinal) && IsBoundary(leaf[2])) return "UDINT";
        if (leaf.Length >= 2 && leaf[0] == 'r' && IsBoundary(leaf[1])) return "REAL";
        if (leaf.Length >= 2 && leaf[0] == 'i' && IsBoundary(leaf[1])) return "INT";
        if (leaf.Length >= 2 && (leaf[0] is 'u' or 'w' or 'n') && IsBoundary(leaf[1])) return "UINT";
        if (leaf.StartsWith("tUINT", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("InHmi", StringComparison.OrdinalIgnoreCase) || leaf.StartsWith("OutHmi", StringComparison.OrdinalIgnoreCase))
            return "UINT";
        return "INT";
    }

    private static byte[] PatchPartAddress(byte[] body, EbObjectSpec spec, string defaultPlc, bool isWordDefault, bool keepVectorGuid, out bool isSymbolic, out string kvxType)
    {
        int pos = CPartClassHdr.Length + 1;
        (_, pos) = ReadMfcUnicodeString(body, pos); // skip description
        pos += 12; // hdr12

        // Read 3 device slots
        int dev0Start = pos;
        (_, int dev1Start) = ReadMfcUnicodeString(body, dev0Start);
        (_, int dev2Start) = ReadMfcUnicodeString(body, dev1Start);
        (_, int metaStart) = ReadMfcUnicodeString(body, dev2Start);

        // Determine target device & type code
        string addr = spec.Address ?? "0";
        string addrType = (spec.AddrType ?? "").Trim().ToUpperInvariant();
        string device = NormalizeDeviceName(spec.Device);

        isSymbolic = addrType is "SYMBOL" or "BOOL" or "SINT" or "INT" or "UINT" or "DINT" or "UDINT" or "REAL" or "LREAL"
            || (!string.IsNullOrEmpty(addr) && !addr.All(char.IsDigit) && addrType is "");

        if (string.IsNullOrEmpty(device))
            device = isSymbolic ? defaultPlc : LocalHmiDevice;

        // LS profile: PW/MW addresses are device-typed (PW_Bit=1/MW_Bit=2), not CIP symbols.
        byte? lsCode = IsLsDevice(device) ? LsAddrTypeCode(addrType) : null;
        if (lsCode.HasValue) isSymbolic = false;

        byte devTypeCode;
        kvxType = "";
        if (lsCode.HasValue)
        {
            devTypeCode = lsCode.Value;
        }
        else if (isSymbolic)
        {
            if (!isWordDefault)
            {
                kvxType = "BOOL";
                devTypeCode = 0xC1; // Symbolic BOOL (CIP 0xC1: KEYENCE KV-X & OMRON NJ/NX)
            }
            else
            {
                kvxType = InferKvxWordType(addrType, addr);
                devTypeCode = kvxType switch
                {
                    "SINT" => 0xC2,
                    "UINT" => 0x0B,
                    "INT" => 0xC3,
                    "UDINT" => 0x06,
                    "DINT" => 0xC4,
                    "REAL" => 0xCA,
                    "LREAL" => 0xCB,
                    _ => 0xC3
                };
            }
        }
        else
        {
            devTypeCode = addrType switch
            {
                "LB" => 0x00,
                "LW" => 0x08,
                "RW" => 0x09,
                "RW_A" => 0x0A,
                _ => isWordDefault ? (byte)0x08 : (byte)0x00
            };
        }

        // Replace Slot1 device name (primary read/write device)
        var newDev1 = EncodeMfcUnicodeString(device);
        int deltaDev1 = newDev1.Length - (dev2Start - dev1Start);
        body = ReplaceRange(body, dev1Start, dev2Start - dev1Start, newDev1);
        metaStart += deltaDev1;

        // meta23 layout: [16B vector shape GUID] + [4B reserved] + [byte devType0] + [byte devType1] + [byte devType2]
        if (keepVectorGuid)
            Buffer.BlockCopy(ShapeRectGuid, 0, body, metaStart, 16);
        else
            Array.Clear(body, metaStart, 16);

        body[metaStart + 20] = devTypeCode;

        // Replace Addr0 right after meta23
        int addr0Start = metaStart + 23;
        (_, int addr1Start) = ReadMfcUnicodeString(body, addr0Start);
        body = ReplaceRange(body, addr0Start, addr1Start - addr0Start, EncodeMfcUnicodeString(addr));

        return body;
    }

    private static byte[] PatchSlot0WriteAddress(byte[] body, string writeDevice, byte writeDevCode, string writeAddr)
    {
        int pos = CPartClassHdr.Length + 1;
        (_, pos) = ReadMfcUnicodeString(body, pos); // skip desc
        pos += 12; // hdr12 -> dev0Start
        int dev0Start = pos;
        (_, int dev1Start) = ReadMfcUnicodeString(body, dev0Start);
        var newDev0 = EncodeMfcUnicodeString(writeDevice);
        body = ReplaceRange(body, dev0Start, dev1Start - dev0Start, newDev0);

        int p = dev0Start + newDev0.Length;
        (_, p) = ReadMfcUnicodeString(body, p); // dev1
        (_, p) = ReadMfcUnicodeString(body, p); // dev2 -> metaStart
        body[p + 21] = writeDevCode;
        p += 23; // addr0
        (_, int addr1Start) = ReadMfcUnicodeString(body, p);
        (_, int addr2Start) = ReadMfcUnicodeString(body, addr1Start);
        body = ReplaceRange(body, addr1Start, addr2Start - addr1Start, EncodeMfcUnicodeString(writeAddr));
        return body;
    }

    private static byte[] PatchEnableCondition(byte[] body, int flagDeltaFromPost, EbObjectSpec spec, string defaultPlc)
    {
        if (string.IsNullOrWhiteSpace(spec.EnableAddress))
            return body;

        string enAddr = spec.EnableAddress.Trim();
        string enType = (spec.EnableAddrType ?? "").Trim().ToUpperInvariant();
        string enDev = NormalizeDeviceName(spec.EnableDevice);
        bool enSym = enType is "SYMBOL" or "BOOL"
            || (!string.IsNullOrEmpty(enAddr) && !enAddr.All(char.IsDigit) && enType is "");
        if (string.IsNullOrEmpty(enDev))
            enDev = enSym ? defaultPlc : LocalHmiDevice;
        byte enCode = LsAddrTypeCode(enType) is byte lsEn && IsLsDevice(enDev)
            ? lsEn
            : enSym ? (byte)0xC1 : (enType switch { "LW" => (byte)0x08, "RW" => (byte)0x09, _ => (byte)0x00 });

        // Locate dev2 (3rd device slot) safely (works even with optional label-lib header prefix)
        int pos = CPartClassHdr.Length + 1;
        (_, pos) = ReadMfcUnicodeString(body, pos);
        int dev0Start = FindFirstCString(body, pos + 12);
        if (dev0Start < 0) return body;
        (_, int dev1Start) = ReadMfcUnicodeString(body, dev0Start);
        (_, int dev2Start) = ReadMfcUnicodeString(body, dev1Start);
        (_, int metaStart) = ReadMfcUnicodeString(body, dev2Start);

        var newDev2 = EncodeMfcUnicodeString(enDev);
        body = ReplaceRange(body, dev2Start, metaStart - dev2Start, newDev2);
        metaStart = dev2Start + newDev2.Length;
        body[metaStart + 22] = enCode;

        int p = metaStart + 23;
        (_, p) = ReadMfcUnicodeString(body, p); // addr0
        (_, int addr2Start) = ReadMfcUnicodeString(body, p); // addr1
        (_, int postStart) = ReadMfcUnicodeString(body, addr2Start); // addr2
        var newAddr2 = EncodeMfcUnicodeString(enAddr);
        body = ReplaceRange(body, addr2Start, postStart - addr2Start, newAddr2);
        postStart = addr2Start + newAddr2.Length;

        // Verified live via sec_cond_on_hide / sec_cond_0x05 / sec_cond_0x0B:
        //   bit0 (0x01) = enabled, bit1 (0x02) = hide when disabled,
        //   bit2 (0x04) = gray text when disabled, bit3 (0x08) = enable when OFF.
        byte beh = (spec.DisableBehavior ?? "hide").Trim().ToLowerInvariant() switch
        {
            "gray" or "grey" => 0x04,
            "disable" or "none" => 0x00,
            _ => 0x02
        };
        byte flag = (byte)(0x01 | beh | (spec.EnableWhenOff ? 0x08 : 0x00));
        if (postStart + flagDeltaFromPost < body.Length)
            body[postStart + flagDeltaFromPost] = flag;
        return body;
    }

    private static int FindFirstCString(byte[] data, int startOffset, int maxScan = 64)
    {
        int end = Math.Min(data.Length - 4, startOffset + maxScan);
        for (int i = startOffset; i <= end; i++)
        {
            if (data[i] == 0xFF && data[i + 1] == 0xFE && data[i + 2] == 0xFF)
                return i;
        }
        return -1;
    }

    private static byte ParseSecurityClass(string? securityClass)
    {
        if (string.IsNullOrWhiteSpace(securityClass)) return 0x00;
        return securityClass.Trim().ToUpperInvariant() switch
        {
            "A" => 0x01,
            "B" => 0x02,
            "C" => 0x03,
            "D" => 0x04,
            "E" => 0x05,
            "F" => 0x06,
            "G" => 0x07,
            "H" => 0x08,
            "I" => 0x09,
            "J" => 0x0A,
            "K" => 0x0B,
            "L" => 0x0C,
            "ADMIN" or "ADMINISTRATOR" => 0x0D,
            _ => 0x00
        };
    }

    private static void PatchSecurityByte(byte[] body, int offset, EbObjectSpec spec, bool forceHideBit)
    {
        if (string.IsNullOrWhiteSpace(spec.SecurityClass) || offset < 0 || offset >= body.Length)
            return;
        byte cls = ParseSecurityClass(spec.SecurityClass);
        if (cls == 0) return;
        bool hide = forceHideBit || spec.HideWhenNoAuth;
        // Default: always enable "当用户无权限操作此类别时弹出提示窗口" (0x20) on any security-restricted control unless explicitly disabled
        bool popup = spec.PopupWhenNoAuth ?? true;
        body[offset] = (byte)(cls | (hide ? 0x40 : 0x00) | (popup ? 0x20 : 0x00));
    }

    private static int LocatePostFlags(byte[] body)
    {
        int pos = CPartClassHdr.Length + 1;
        (_, pos) = ReadMfcUnicodeString(body, pos); // desc
        pos += 12;
        for (int k = 0; k < 3; k++) (_, pos) = ReadMfcUnicodeString(body, pos); // 3 devs
        pos += 23; // meta23
        for (int k = 0; k < 3; k++) (_, pos) = ReadMfcUnicodeString(body, pos); // 3 addrs
        return pos;
    }

    private static int FindRect(byte[] body, int l, int t, int r, int b)
    {
        var pat = new byte[16];
        BitConverter.TryWriteBytes(pat.AsSpan(0, 4), l);
        BitConverter.TryWriteBytes(pat.AsSpan(4, 4), t);
        BitConverter.TryWriteBytes(pat.AsSpan(8, 4), r);
        BitConverter.TryWriteBytes(pat.AsSpan(12, 4), b);
        return FindBytes(body, pat);
    }

    private static byte[] PatchBodyRect(byte[] body, int ol, int ot, int or_, int ob, int x, int y, int w, int h)
    {
        int ri = FindRect(body, ol, ot, or_, ob);
        if (ri < 0) throw new InvalidDataException($"Prototype rect ({ol},{ot},{or_},{ob}) not found.");
        BitConverter.TryWriteBytes(body.AsSpan(ri, 4), x);
        BitConverter.TryWriteBytes(body.AsSpan(ri + 4, 4), y);
        BitConverter.TryWriteBytes(body.AsSpan(ri + 8, 4), x + w);
        BitConverter.TryWriteBytes(body.AsSpan(ri + 12, 4), y + h);
        return body;
    }

    private static byte[] PatchPartColors(byte[] body, int x, int y, int w, int h, string fill0, string border0, string fill1, string border1)
    {
        int ri = FindRect(body, x, y, x + w, y + h);
        if (ri < 0) return body;
        var f0 = ParseColorRef(fill0, [0x1B, 0x2C, 0x46, 0x00]);
        var b0 = ParseColorRef(border0, [0x24, 0x34, 0x4C, 0x00]);
        var f1 = ParseColorRef(fill1, [0x26, 0xC2, 0x81, 0x00]);
        var b1 = ParseColorRef(border1, [0x26, 0xC2, 0x81, 0x00]);
        // Slot 0 = state 0, Slot 1 = state 1, Slot 2 = state 2
        Buffer.BlockCopy(f0, 0, body, ri + 17, 4);
        Buffer.BlockCopy(b0, 0, body, ri + 21, 4);
        Buffer.BlockCopy(f1, 0, body, ri + 25, 4);
        Buffer.BlockCopy(b1, 0, body, ri + 29, 4);
        Buffer.BlockCopy(f0, 0, body, ri + 33, 4);
        Buffer.BlockCopy(b0, 0, body, ri + 37, 4);
        return body;
    }

    private static (int tx, int ty, double estW, double estH) ComputeTextLayout(string text, int fontSize, int x, int y, int w, int h, byte align, int padX = 8)
    {
        // Calibrated for SimHei (黑体) & Arial in EasyBuilder Pro (96 DPI: 1pt = 1.333px):
        //   CJK glyphs ≈ 1.33*pt wide, ASCII ≈ 0.68*pt wide, rendered cap/glyph height ≈ 1.35*pt.
        double estW = 0;
        foreach (char c in text ?? "")
            estW += c > 127 ? fontSize * 1.33 : fontSize * 0.68;
        double estH = fontSize * 1.35;

        int tx = align switch
        {
            1 => x + Math.Max(1, (int)Math.Round((w - estW) / 2.0)),
            2 => x + Math.Max(1, (int)Math.Round(w - estW - padX)),
            _ => x + padX
        };
        int ty = y + Math.Max(1, (int)Math.Round((h - estH) / 2.0));
        return (tx, ty, estW, estH);
    }

    private static (int tx, int ty) ComputeTextOrigin(string text, int fontSize, int x, int y, int w, int h, byte align, int padX = 8)
    {
        var (tx, ty, _, _) = ComputeTextLayout(text, fontSize, x, y, w, h, align, padX);
        return (tx, ty);
    }

    private static byte[] PatchStateLabels(byte[] body, string lbl0, string lbl1, string font, int fontSize, string fg0Hex, string fg1Hex, int x, int y, int w, int h, byte align)
    {
        var emptyPlusBahn = Combine(EncodeMfcUnicodeString(""), EncodeMfcUnicodeString("Bahnschrift"));
        var newFont = EncodeMfcUnicodeString(font);

        var labels = new[] { (lbl0, fg0Hex), (lbl1, fg1Hex) };
        int searchStart = 0;

        foreach (var (txt, fgHex) in labels)
        {
            int idx = FindBytes(body, emptyPlusBahn, searchStart);
            if (idx < 0) break;

            var repl = Combine(EncodeMfcUnicodeString(txt), newFont);
            body = ReplaceRange(body, idx, emptyPlusBahn.Length, repl);

            int after = idx + repl.Length;
            body[after] = (byte)Math.Clamp(fontSize, 8, 72);
            var (tx, ty) = ComputeTextOrigin(txt, fontSize, x, y, w, h, align, padX: 12);
            BitConverter.TryWriteBytes(body.AsSpan(after + 1, 4), tx);
            BitConverter.TryWriteBytes(body.AsSpan(after + 5, 4), ty);
            var fg = ParseColorRef(fgHex, [0xE8, 0xEE, 0xF7, 0x00]);
            Buffer.BlockCopy(fg, 0, body, after + 9, 4);
            body[after + 13] = align;

            searchStart = after + 14;
        }

        return body;
    }

    private static byte[] Combine(byte[] a, byte[] b)
    {
        var r = new byte[a.Length + b.Length];
        Buffer.BlockCopy(a, 0, r, 0, a.Length);
        Buffer.BlockCopy(b, 0, r, a.Length, b.Length);
        return r;
    }

    private static string FormatColorRef(byte[] buf, int offset)
    {
        if (offset < 0 || offset + 3 > buf.Length) return "";
        return $"#{buf[offset]:X2}{buf[offset + 1]:X2}{buf[offset + 2]:X2}";
    }

    private static bool TryReadMfcUnicodeString(byte[] data, int offset, out string text, out int nextOffset)
    {
        text = "";
        nextOffset = offset;
        if (offset < 0 || offset + 4 > data.Length) return false;
        if (data[offset] != 0xFF || data[offset + 1] != 0xFE || data[offset + 2] != 0xFF) return false;
        int len;
        int strStart;
        if (data[offset + 3] < 0xFF)
        {
            len = data[offset + 3];
            strStart = offset + 4;
        }
        else
        {
            if (offset + 6 > data.Length) return false;
            len = BitConverter.ToUInt16(data, offset + 4);
            strStart = offset + 6;
        }
        if (len > 4096 || strStart + len * 2 > data.Length) return false;
        text = Encoding.Unicode.GetString(data, strStart, len * 2);
        nextOffset = strStart + len * 2;
        return true;
    }

    private static string? DecodeSecurityClass(int clsCode) => clsCode switch
    {
        0x01 => "A",
        0x02 => "B",
        0x03 => "C",
        0x04 => "D",
        0x05 => "E",
        0x06 => "F",
        0x07 => "G",
        0x08 => "H",
        0x09 => "I",
        0x0A => "J",
        0x0B => "K",
        0x0C => "L",
        0x0D => "Admin",
        _ => null
    };

    private static string DecodeDevTypeCode(byte code) => code switch
    {
        0xC1 => "BOOL",
        0xC2 => "SINT",
        0x0B => "UINT",
        0xC3 => "INT",
        0x06 => "UDINT",
        0xC4 => "DINT",
        0xCA => "REAL",
        0xCB => "LREAL",
        0xD4 => "STRING",
        0x00 => "LB",
        0x01 => "PW_Bit",   // LS profile (other drivers may reuse; readback is profile-scoped)
        0x02 => "MW_Bit",   // LS profile
        0x08 => "LW",
        0x09 => "RW",
        0x0A => "RW_A",
        _ => $"0x{code:X2}"
    };

    private static bool TryParseCPartHeader(
        byte[] raw, int bodyPos,
        out byte subtype, out string desc,
        out string dev0, out string dev1, out string dev2,
        out byte dt0, out byte dt1, out byte dt2,
        out string addr0, out string addr1, out string addr2,
        out int postPos)
    {
        subtype = 0; desc = ""; dev0 = ""; dev1 = ""; dev2 = "";
        dt0 = 0; dt1 = 0; dt2 = 0; addr0 = ""; addr1 = ""; addr2 = ""; postPos = 0;
        if (bodyPos < 0 || bodyPos + 64 >= raw.Length) return false;
        subtype = raw[bodyPos];
        if (subtype == 0 || subtype > 0x7F) return false;

        int p = bodyPos + 1;
        if (!TryReadMfcUnicodeString(raw, p, out desc, out p)) return false;
        // Skip hdr12 (or optional label-lib header prefix before dev0 CString)
        int dev0Pos = FindFirstCString(raw, p + 12, maxScan: 48);
        if (dev0Pos < 0) return false;
        p = dev0Pos;
        if (!TryReadMfcUnicodeString(raw, p, out dev0, out p)) return false;
        if (!TryReadMfcUnicodeString(raw, p, out dev1, out p)) return false;
        if (!TryReadMfcUnicodeString(raw, p, out dev2, out p)) return false;
        if (p + 23 >= raw.Length) return false;
        dt0 = raw[p + 20];
        dt1 = raw[p + 21];
        dt2 = raw[p + 22];
        p += 23;
        if (!TryReadMfcUnicodeString(raw, p, out addr0, out p)) return false;
        if (!TryReadMfcUnicodeString(raw, p, out addr1, out p)) return false;
        if (!TryReadMfcUnicodeString(raw, p, out addr2, out p)) return false;
        postPos = p;
        return true;
    }

    private static bool IsLikelyCDrawBody(byte[] raw, int bodyPos)
    {
        if (bodyPos < 0 || bodyPos + 0x78 > raw.Length) return false;
        byte sub = raw[bodyPos];
        if (sub == 0 || sub > 0x20) return false;
        int rectPos = bodyPos + (0x30 - 17);
        int l = BitConverter.ToInt32(raw, rectPos);
        int t = BitConverter.ToInt32(raw, rectPos + 4);
        int r = BitConverter.ToInt32(raw, rectPos + 8);
        int b = BitConverter.ToInt32(raw, rectPos + 12);
        if (l < -200 || t < -200 || r > 3000 || b > 3000 || r < l || b < t) return false;
        if (r == 0 && b == 0 && l == 0 && t == 0) return false;
        return true;
    }

    /// <summary>
    /// Decodes a multi-object EBClipboardObject binary stream (copied from EasyBuilder Pro via Ctrl+A/Ctrl+C)
    /// into structured HMI object specs including exact coordinates, RGB colors, Chinese labels, and PLC tags.
    /// </summary>
    public static object ParseClipboardBlob(byte[] raw)
    {
        if (raw.Length < 0x50)
            return new { valid = false, error = "Clipboard payload too small.", sizeBytes = raw.Length };

        int left = BitConverter.ToInt32(raw, 0x18);
        int top = BitConverter.ToInt32(raw, 0x1C);
        int right = BitConverter.ToInt32(raw, 0x20);
        int bottom = BitConverter.ToInt32(raw, 0x24);
        ushort srcWin = BitConverter.ToUInt16(raw, 0x0E);

        int firstPart = FindBytes(raw, CPartClassHdr);
        int firstDraw = FindBytes(raw, CDrawClassHdr);
        int startIdx = (firstPart >= 0 && firstDraw >= 0) ? Math.Min(firstPart, firstDraw)
                     : (firstPart >= 0 ? firstPart : firstDraw);
        if (startIdx < 2)
            return new { valid = false, error = "No CPartObject or CDrawObject stream found.", sizeBytes = raw.Length };

        ushort declaredCount = BitConverter.ToUInt16(raw, startIdx - 2);

        // Locate every object entry (full class header or 0x80xx MFC back-ref tag)
        var entries = new List<(string cls, int hdrPos, int bodyPos)>();
        ushort drawTag = 0, partTag = 0;
        int cur = startIdx;
        int objSeq = 0;

        while (cur < raw.Length - 2 && entries.Count < Math.Max((int)declaredCount + 4, 2000))
        {
            if (cur + CDrawClassHdr.Length <= raw.Length && raw.AsSpan(cur, CDrawClassHdr.Length).SequenceEqual(CDrawClassHdr))
            {
                if (drawTag == 0) drawTag = (ushort)(0x8000 | (objSeq + (partTag != 0 ? 2 : 1)));
                int bodyPos = cur + CDrawClassHdr.Length;
                entries.Add(("CDrawObject", cur, bodyPos));
                objSeq++;
                cur = bodyPos + 120; // CDrawObject rect body is ~137 bytes
                continue;
            }
            if (cur + CPartClassHdr.Length <= raw.Length && raw.AsSpan(cur, CPartClassHdr.Length).SequenceEqual(CPartClassHdr))
            {
                if (partTag == 0) partTag = (ushort)(0x8000 | (objSeq + (drawTag != 0 ? 2 : 1)));
                int bodyPos = cur + CPartClassHdr.Length;
                entries.Add(("CPartObject", cur, bodyPos));
                objSeq++;
                cur = bodyPos + 64;
                continue;
            }

            ushort maybeTag = BitConverter.ToUInt16(raw, cur);
            if (partTag != 0 && maybeTag == partTag && TryParseCPartHeader(raw, cur + 2, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out _, out int postP))
            {
                entries.Add(("CPartObject", cur, cur + 2));
                objSeq++;
                cur = postP + 16;
                continue;
            }
            if (drawTag != 0 && maybeTag == drawTag && IsLikelyCDrawBody(raw, cur + 2))
            {
                // Verify that right before cur+139 (rect body length = 137) is EOF or another valid header/tag
                int expectedEnd = cur + 2 + 137;
                bool boundaryOk = expectedEnd >= raw.Length - 4
                    || (expectedEnd + 2 <= raw.Length && (
                        BitConverter.ToUInt16(raw, expectedEnd) == drawTag
                        || BitConverter.ToUInt16(raw, expectedEnd) == partTag
                        || (expectedEnd + 4 <= raw.Length && raw[expectedEnd] == 0xFF && raw[expectedEnd + 1] == 0xFF && raw[expectedEnd + 2] == 0x01 && raw[expectedEnd + 3] == 0x00)));
                if (boundaryOk)
                {
                    entries.Add(("CDrawObject", cur, cur + 2));
                    objSeq++;
                    cur = expectedEnd;
                    continue;
                }
            }
            cur++;
        }

        var decoded = new List<object>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            var (cls, _, bodyPos) = entries[i];
            int endPos = (i + 1 < entries.Count) ? entries[i + 1].hdrPos : raw.Length;

            if (cls == "CDrawObject")
            {
                byte sub = raw[bodyPos];
                int rp = bodyPos + (0x30 - 17);
                int x1 = BitConverter.ToInt32(raw, rp);
                int y1 = BitConverter.ToInt32(raw, rp + 4);
                int x2 = BitConverter.ToInt32(raw, rp + 8);
                int y2 = BitConverter.ToInt32(raw, rp + 12);
                string fc = FormatColorRef(raw, bodyPos + (0x41 - 17));
                string bc = FormatColorRef(raw, bodyPos + (0x45 - 17));
                decoded.Add(new
                {
                    index = i,
                    type = sub == 0x04 ? "rect" : $"draw_0x{sub:X2}",
                    x = x1, y = y1, w = x2 - x1, h = y2 - y1,
                    fillColor = fc,
                    borderColor = bc
                });
            }
            else
            {
                if (!TryParseCPartHeader(raw, bodyPos, out byte sub, out string desc, out string dev0, out string dev1, out string dev2, out byte dt0, out byte dt1, out byte dt2, out string addr0, out string addr1, out string addr2, out int postPos))
                    continue;

                string kind = sub switch
                {
                    0x15 => "text",
                    0x17 => "bit_lamp",
                    0x18 => "word_lamp",
                    0x19 => "set_bit",
                    0x1B => "toggle_switch",
                    0x1C => "word_switch",
                    0x1D or 0x1E => "numeric",
                    0x1F or 0x20 => "ascii",
                    0x21 => "func_key",
                    0x40 => "option_list",
                    _ => $"part_0x{sub:X2}"
                };

                // Multi-state objects (0x18 word_lamp, 0x1C word_switch, 0x40 option_list) shift post-section offsets by (stateCount - 2) * 6
                int? stateCount = null;
                int multiExtra = 0;
                if (sub is 0x18 or 0x1C or 0x40 && postPos + 0x12 <= endPos)
                {
                    int sc = BitConverter.ToUInt16(raw, postPos + 0x10);
                    if (sc is >= 1 and <= 256)
                    {
                        stateCount = sc;
                        multiExtra = Math.Max(0, sc - 2) * 6;
                    }
                }

                // 1) Decode Security Class (A..L/Admin), hideWhenNoAuth, popupWhenNoAuth & Security Enable Condition
                string? secClass = null;
                bool? hideNoAuth = null;
                bool? popupNoAuth = null;
                object? enableCondition = null;
                int enFlagDelta = sub switch
                {
                    0x15 or 0x1D or 0x1E => 0x5C,
                    0x1F or 0x20 => 0x59,
                    0x18 or 0x1C or 0x40 => 0x64 + multiExtra,
                    _ => 0x64
                };

                if (sub is 0x1F or 0x20)
                {
                    if (postPos + 0x5B < endPos)
                    {
                        secClass = DecodeSecurityClass(raw[postPos + 0x5A]);
                        if (secClass != null)
                        {
                            byte sf = raw[postPos + 0x5B];
                            hideNoAuth = (sf & 0x40) != 0;
                            popupNoAuth = (sf & 0x20) != 0;
                        }
                    }
                }
                else
                {
                    int secDelta = sub switch
                    {
                        0x15 or 0x1D or 0x1E => 0x5D,
                        0x18 or 0x1C or 0x40 => 0x65 + multiExtra,
                        _ => 0x65
                    };
                    if (postPos + secDelta < endPos)
                    {
                        byte sb = raw[postPos + secDelta];
                        secClass = DecodeSecurityClass(sb & 0x1F);
                        if (secClass != null)
                        {
                            hideNoAuth = (sb & 0x40) != 0;
                            popupNoAuth = (sb & 0x20) != 0;
                        }
                    }
                }

                if (postPos + enFlagDelta < endPos)
                {
                    byte eb = raw[postPos + enFlagDelta];
                    if ((eb & 0x01) != 0)
                    {
                        string beh = (eb & 0x02) != 0 ? "hide" : (eb & 0x04) != 0 ? "gray" : "disable";
                        enableCondition = new
                        {
                            device = dev2,
                            addrType = DecodeDevTypeCode(dt2),
                            address = addr2,
                            enableWhenOff = (eb & 0x08) != 0,
                            disableBehavior = beh
                        };
                    }
                }

                // 2) Decode switchMode, holdTimeSec, separateWriteAddr (set_bit / toggle_switch / word_switch)
                string? switchMode = null;
                double? holdTimeSec = null;
                bool? separateWriteAddr = null;
                string? writeDevice = null, writeAddrType = null, writeAddress = null;
                if (sub is 0x19 or 0x1B && postPos + 0x5C <= endPos)
                {
                    switchMode = DecodeSwitchMode(raw[postPos + 0x0E]);
                    holdTimeSec = DecodeHoldTimeSec(raw[postPos + 0x5B]);
                }
                if (sub == 0x1C && postPos + 0x5C + multiExtra <= endPos)
                {
                    holdTimeSec = DecodeHoldTimeSec(raw[postPos + 0x5B + multiExtra]);
                }
                if (sub == 0x1B && postPos + 0x7F <= endPos)
                {
                    separateWriteAddr = raw[postPos + 0x7E] == 0x02;
                    if (separateWriteAddr == true)
                    {
                        writeDevice = dev0;
                        writeAddrType = DecodeDevTypeCode(dt1);
                        writeAddress = addr1;
                    }
                }
                else if (sub == 0x1C && postPos + 0x7F + multiExtra <= endPos)
                {
                    separateWriteAddr = raw[postPos + 0x7E + multiExtra] == 0x02;
                    if (separateWriteAddr == true)
                    {
                        writeDevice = dev0;
                        writeAddrType = DecodeDevTypeCode(dt1);
                        writeAddress = addr1;
                    }
                }

                // 2b) Decode option_list style & background color
                string? listStyle = null;
                string? bgColor = null;
                if (sub == 0x40 && postPos + 0x6D + multiExtra <= endPos)
                {
                    listStyle = raw[postPos + 0x07] == 0x08 ? "list" : "dropdown";
                    bgColor = FormatColorRef(raw, postPos + 0x69 + multiExtra);
                }

                // 3) Decode ASCII wordCount & readOnly
                bool? readOnlyFlag = null;
                int? wordCount = null;
                if (sub is 0x1F or 0x20 && postPos + 0x05 <= endPos)
                {
                    readOnlyFlag = (sub == 0x20);
                    wordCount = BitConverter.ToUInt16(raw, postPos + 0x03);
                }

                // 4) Decode Numeric format, digits/decimals, linear scaling, constant & dynamic limits!
                string? dataFormat = null;
                int? digits = null, decimals = null, scaleMode = null;
                double? devMin = null, devMax = null, scaleMin = null, scaleMax = null;
                bool? dynamicLimit = null;
                string? limitDevice = null, limitAddrType = null, limitAddress = null;
                int numericRectSearchStart = -1;

                if (sub is 0x1D or 0x1E && postPos + 0x85 < endPos)
                {
                    readOnlyFlag = (sub == 0x1E);
                    // Dynamically skip variable-length PLC device CString at post+0x81 (handles KEYENCE, OMRON, Local HMI)
                    if (TryReadMfcUnicodeString(raw, postPos + 0x81, out _, out int fmtBase) && fmtBase + 36 <= endPos)
                    {
                        byte fmtCode = (byte)(raw[fmtBase] & 0x1F);
                        dataFormat = fmtCode switch
                        {
                            0x06 => "16-bit Unsigned",
                            0x07 => "16-bit Signed",
                            0x08 => "32-bit Unsigned",
                            0x09 => "32-bit Signed",
                            0x0A => "32-bit Float",
                            _ => $"0x{raw[fmtBase]:X2}"
                        };
                        scaleMode = raw[fmtBase + 1];
                        digits = raw[fmtBase + 2];
                        decimals = raw[fmtBase + 3];
                        devMin = BitConverter.ToDouble(raw, fmtBase + 4);
                        devMax = BitConverter.ToDouble(raw, fmtBase + 12);
                        scaleMin = BitConverter.ToDouble(raw, fmtBase + 20);
                        scaleMax = BitConverter.ToDouble(raw, fmtBase + 28);
                        dynamicLimit = raw[postPos + 0x09] == 0x00;

                        int afterLimSlot = fmtBase + 36;
                        if (afterLimSlot + 5 < endPos && TryReadMfcUnicodeString(raw, afterLimSlot + 1, out string limAddr, out int afterLimStr))
                        {
                            if (dynamicLimit == true)
                            {
                                limitDevice = dev0;
                                limitAddrType = DecodeDevTypeCode(raw[afterLimSlot]);
                                limitAddress = limAddr;
                            }
                            numericRectSearchStart = afterLimStr;
                        }
                    }
                }

                // 5) Locate body rect & fill/border colors
                int? rectDelta = sub switch
                {
                    0x15 => 0xA9,
                    0x17 => 0xB9,
                    0x18 => 0xC1 + multiExtra,
                    0x19 or 0x1B => 0xB2,
                    0x1C => 0xE9 + multiExtra,
                    0x1F or 0x20 => 0xD1,
                    0x21 => 0xB8,
                    0x40 => 0xE0 + multiExtra,
                    _ => null
                };

                int rp = -1;
                if (sub == 0x40)
                {
                    // OptionList may have optional CCharDouble value list before bodyRect; search marker [0x72, 0x00, 0x73, 0x00] right before bodyRect!
                    int searchFrom = Math.Min(endPos - 20, postPos + 0xC0 + multiExtra);
                    for (int cand = searchFrom; cand <= endPos - 20; cand++)
                    {
                        if (raw[cand] == 0x72 && raw[cand + 1] == 0x00 && raw[cand + 2] == 0x73 && raw[cand + 3] == 0x00)
                        {
                            rp = cand + 4;
                            break;
                        }
                    }
                }
                if (rp < 0 && rectDelta.HasValue && postPos + rectDelta.Value + 16 <= endPos)
                {
                    rp = postPos + rectDelta.Value;
                }
                else if (sub is 0x1D or 0x1E && numericRectSearchStart > 0)
                {
                    // Deterministic walk over the 10 notification/auxiliary CStrings after dynamic-limit slot,
                    // followed by the fixed 39-byte header [0x0E, 0,0,0, 0,0,0,0, sub, ...] right before bodyRect.
                    int q = numericRectSearchStart;
                    int[] gaps = [6, 7, 0, 1, 6, 1, 1, 6, 2, 0];
                    bool walkedOk = true;
                    foreach (int g in gaps)
                    {
                        q += g;
                        if (!TryReadMfcUnicodeString(raw, q, out _, out int nq))
                        {
                            walkedOk = false;
                            break;
                        }
                        q = nq;
                    }
                    if (walkedOk && q + 39 + 16 <= endPos)
                    {
                        rp = q + 39;
                    }
                    else
                    {
                        // Fallback: search for [0x0E, 0,0,0, 0,0,0,0, sub, 0,0,0] marker right before bodyRect
                        for (int cand = numericRectSearchStart; cand <= endPos - 55; cand++)
                        {
                            if (raw[cand] == 0x0E && raw[cand + 1] == 0 && raw[cand + 2] == 0 && raw[cand + 3] == 0
                                && raw[cand + 4] == 0 && raw[cand + 5] == 0 && raw[cand + 6] == 0 && raw[cand + 7] == 0
                                && raw[cand + 8] == sub && raw[cand + 9] == 0 && raw[cand + 10] == 0 && raw[cand + 11] == 0)
                            {
                                rp = cand + 39;
                                break;
                            }
                        }
                    }
                }

                int x = 0, y = 0, w = 0, h = 0;
                string? fill0 = null, border0 = null, fill1 = null, border1 = null;
                if (rp >= 0 && rp + 16 <= endPos)
                {
                    x = BitConverter.ToInt32(raw, rp);
                    y = BitConverter.ToInt32(raw, rp + 4);
                    w = BitConverter.ToInt32(raw, rp + 8) - x;
                    h = BitConverter.ToInt32(raw, rp + 12) - y;
                    if (sub is 0x17 or 0x18 or 0x1B or 0x1C && rp + 33 <= endPos)
                    {
                        fill0 = FormatColorRef(raw, rp + 17);
                        border0 = FormatColorRef(raw, rp + 21);
                        fill1 = FormatColorRef(raw, rp + 25);
                        border1 = FormatColorRef(raw, rp + 29);
                    }
                    else if (sub is 0x1D or 0x1E && rp + 25 <= endPos)
                    {
                        fill0 = FormatColorRef(raw, rp + 17);
                        border0 = FormatColorRef(raw, rp + 21);
                    }
                }

                // 6) Decode func_key funcMode & targetWindow
                string? funcMode = null;
                int? targetWin = null;
                if (sub == 0x21 && postPos + 0x91 <= endPos)
                {
                    funcMode = raw[postPos + 0x8D] switch
                    {
                        0x00 => "change",
                        0x01 => "common",
                        0x02 => "popup",
                        0x03 => "close",
                        0x04 => "back",
                        _ => $"0x{raw[postPos + 0x8D]:X2}"
                    };
                    targetWin = BitConverter.ToUInt16(raw, postPos + 0x8F);
                }

                // 7) Extract visible Unicode text runs after body rect
                var labels = new List<string>();
                int scanStart = rp >= 0 ? Math.Min(endPos, rp + 16) : postPos;
                string? detectedFont = null;
                int? detectedFontSize = null;
                string? detectedTextColor = null;
                for (int p = scanStart; p < endPos - 4; p++)
                {
                    if (TryReadMfcUnicodeString(raw, p, out string s, out int np))
                    {
                        if (s is "Microsoft YaHei" or "黑体" or "Arial" or "Bahnschrift" or "SimSun" or "Tahoma" or "Consolas")
                        {
                            detectedFont ??= s;
                            if (detectedFontSize is null && np + 14 <= endPos)
                            {
                                detectedFontSize = raw[np];
                                detectedTextColor = FormatColorRef(raw, np + 9);
                            }
                        }
                        else if (!string.IsNullOrEmpty(s))
                        {
                            labels.Add(s);
                        }
                        p = np - 1;
                    }
                }

                string? addrType = sub is 0x15 or 0x21 ? null : DecodeDevTypeCode(dt0);
                List<string>? decodedStates = sub is 0x18 or 0x1C ? labels : null;
                List<string>? decodedItems = null;
                if (sub == 0x40)
                {
                    var itemList = new List<string>(labels);
                    if (stateCount.HasValue && itemList.Count == stateCount.Value && string.IsNullOrWhiteSpace(itemList[^1]))
                        itemList.RemoveAt(itemList.Count - 1);
                    decodedItems = itemList;
                }

                decoded.Add(new
                {
                    index = i,
                    type = kind,
                    x, y, w, h,
                    description = string.IsNullOrEmpty(desc) ? null : desc,
                    device = sub is 0x15 or 0x21 ? null : dev1,
                    addrType,
                    address = sub is 0x15 or 0x21 ? null : addr0,
                    separateWriteAddr,
                    writeDevice,
                    writeAddrType,
                    writeAddress,
                    switchMode,
                    holdTimeSec,
                    stateCount,
                    states = decodedStates,
                    items = decodedItems,
                    listStyle,
                    bgColor,
                    readOnly = readOnlyFlag,
                    wordCount,
                    dataFormat,
                    digits,
                    decimals,
                    scaleMode,
                    devMin,
                    devMax,
                    scaleMin,
                    scaleMax,
                    dynamicLimit,
                    limitDevice,
                    limitAddrType,
                    limitAddress,
                    securityClass = secClass,
                    hideWhenNoAuth = hideNoAuth,
                    popupWhenNoAuth = popupNoAuth,
                    enableCondition,
                    funcMode,
                    targetWindow = targetWin,
                    text = sub is 0x18 or 0x1C or 0x40 ? null : (labels.Count > 0 ? labels[0] : null),
                    text1 = sub is 0x18 or 0x1C or 0x40 ? null : (labels.Count > 1 && labels[1] != labels[0] ? labels[1] : null),
                    font = detectedFont,
                    fontSize = detectedFontSize,
                    textColor = detectedTextColor,
                    fillColor = fill0,
                    borderColor = border0,
                    fillColor1 = fill1,
                    borderColor1 = border1
                });
            }
        }

        return new
        {
            valid = true,
            sourceWindowId = srcWin,
            sizeBytes = raw.Length,
            declaredObjectCount = declaredCount,
            parsedObjectCount = decoded.Count,
            boundingRect = new { left, top, right, bottom, width = right - left, height = bottom - top },
            objects = decoded
        };
    }

    /// <summary>
    /// Inspects a raw EBClipboardObject byte array and extracts human-readable object summary.
    /// </summary>
    public static object InspectBlobSummary(byte[] raw)
    {
        if (raw.Length < 0x80) return new { valid = false, size = raw.Length };
        int left = BitConverter.ToInt32(raw, 0x18);
        int top = BitConverter.ToInt32(raw, 0x1C);
        int right = BitConverter.ToInt32(raw, 0x20);
        int bottom = BitConverter.ToInt32(raw, 0x24);
        ushort srcWin = BitConverter.ToUInt16(raw, 0x0E);

        var strings = new List<string>();
        int pos = 0;
        while (pos < raw.Length - 4)
        {
            if (raw[pos] == 0xFF && raw[pos + 1] == 0xFE && raw[pos + 2] == 0xFF && raw[pos + 3] < 0xFF)
            {
                int n = raw[pos + 3];
                if (n > 0 && pos + 4 + n * 2 <= raw.Length)
                {
                    var s = Encoding.Unicode.GetString(raw, pos + 4, n * 2);
                    if (!string.IsNullOrWhiteSpace(s)) strings.Add(s);
                    pos += 4 + n * 2;
                    continue;
                }
            }
            pos++;
        }

        return new
        {
            valid = true,
            sizeBytes = raw.Length,
            sourceWindowId = srcWin,
            boundingRect = new { left, top, right, bottom, width = right - left, height = bottom - top },
            extractedStrings = strings.Distinct().Take(30).ToList()
        };
    }
}
