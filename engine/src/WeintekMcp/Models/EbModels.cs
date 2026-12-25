using System.Text.Json.Serialization;

namespace WeintekMcp.Models;

/// <summary>
/// Declarative specification of a single HMI object to materialize into an EBClipboardObject stream.
/// </summary>
public sealed class EbObjectSpec
{
    /// <summary>Object kind: rect | text | bit_lamp | set_bit | numeric | func_key</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "rect";

    [JsonPropertyName("x")]
    public int X { get; set; }

    [JsonPropertyName("y")]
    public int Y { get; set; }

    [JsonPropertyName("w")]
    public int W { get; set; } = 100;

    [JsonPropertyName("h")]
    public int H { get; set; } = 40;

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    /// <summary>Text content (for text / func_key / single-label controls) or State 0 label.</summary>
    [JsonPropertyName("text")]
    public string? Text { get; set; }

    /// <summary>State 1 label (for bit_lamp / set_bit).</summary>
    [JsonPropertyName("text1")]
    public string? Text1 { get; set; }

    [JsonPropertyName("font")]
    public string Font { get; set; } = "黑体";

    [JsonPropertyName("fontSize")]
    public int FontSize { get; set; } = 14;

    /// <summary>left | center | right</summary>
    [JsonPropertyName("align")]
    public string Align { get; set; } = "center";

    /// <summary>Hex RGB color like #152238 (State 0 fill / background).</summary>
    [JsonPropertyName("fillColor")]
    public string? FillColor { get; set; }

    /// <summary>Hex RGB color like #24344C (State 0 border).</summary>
    [JsonPropertyName("borderColor")]
    public string? BorderColor { get; set; }

    /// <summary>Hex RGB color for State 1 fill (optional).</summary>
    [JsonPropertyName("fillColor1")]
    public string? FillColor1 { get; set; }

    /// <summary>Hex RGB color for State 1 border (optional).</summary>
    [JsonPropertyName("borderColor1")]
    public string? BorderColor1 { get; set; }

    /// <summary>Hex RGB color for text / numeric foreground (State 0).</summary>
    [JsonPropertyName("textColor")]
    public string? TextColor { get; set; }

    /// <summary>Hex RGB color for State 1 text foreground (optional).</summary>
    [JsonPropertyName("textColor1")]
    public string? TextColor1 { get; set; }

    /// <summary>PLC or HMI device name: "Local HMI", "KEYENCE KV-8000/KV-X", "OMRON EtherNet/IP (NJ/NX Series)" or "LS XBM/XBC/XGK CPU DIRECT" (EBPro-Muse profile, driver ID 92; addrType PW_Bit/MW_Bit).</summary>
    [JsonPropertyName("device")]
    public string? Device { get; set; }

    /// <summary>Address type: SYMBOL | BOOL | INT | UINT | DINT | UDINT | REAL | LB | LW | RW (defaults inferred from device/type/prefix).</summary>
    [JsonPropertyName("addrType")]
    public string? AddrType { get; set; }

    /// <summary>Address value (e.g. "100" for LB/LW or "g_bHmiStart" for KV-X symbol).</summary>
    [JsonPropertyName("address")]
    public string? Address { get; set; }

    /// <summary>Optional integer digits count for numeric (default 4).</summary>
    [JsonPropertyName("digits")]
    public int? Digits { get; set; }

    /// <summary>Optional decimal digits count for numeric (default 2 for REAL, 0 for integer).</summary>
    [JsonPropertyName("decimals")]
    public int? Decimals { get; set; }

    /// <summary>Optional scaling mode for numeric: 0=None, 1=Linear interpolation (内插法).</summary>
    [JsonPropertyName("scaleMode")]
    public int? ScaleMode { get; set; }

    /// <summary>Optional device lower limit (设备下限) for numeric.</summary>
    [JsonPropertyName("devMin")]
    public double? DevMin { get; set; }

    /// <summary>Optional device upper limit (设备上限) for numeric.</summary>
    [JsonPropertyName("devMax")]
    public double? DevMax { get; set; }

    /// <summary>Optional scaled display lower limit (比例最小值) for numeric.</summary>
    [JsonPropertyName("scaleMin")]
    public double? ScaleMin { get; set; }

    /// <summary>Optional scaled display upper limit (比例最大值) for numeric.</summary>
    [JsonPropertyName("scaleMax")]
    public double? ScaleMax { get; set; }

    /// <summary>Enable dynamic upper/lower limits (动态限制) for numeric.</summary>
    [JsonPropertyName("dynamicLimit")]
    public bool DynamicLimit { get; set; } = false;

    /// <summary>Device name for dynamic limits (e.g. "KEYENCE KV-8000/KV-X" or "Local HMI").</summary>
    [JsonPropertyName("limitDevice")]
    public string? LimitDevice { get; set; }

    /// <summary>Address type for dynamic limits (LW | RW | REAL | DINT | UDINT | INT | UINT).</summary>
    [JsonPropertyName("limitAddrType")]
    public string? LimitAddrType { get; set; }

    /// <summary>Start address/tag for dynamic limits (lower=addr, upper=next consecutive element).</summary>
    [JsonPropertyName("limitAddress")]
    public string? LimitAddress { get; set; }

    /// <summary>Optional user restriction class: A..L or Admin (e.g. "C" for Class C).</summary>
    [JsonPropertyName("securityClass")]
    public string? SecurityClass { get; set; }

    /// <summary>Hide object when user lacks securityClass permission (default false).</summary>
    [JsonPropertyName("hideWhenNoAuth")]
    public bool HideWhenNoAuth { get; set; } = false;

    /// <summary>Show unauthorized popup prompt (0x20 bit) when user lacks securityClass permission (default true whenever securityClass is set and not hidden).</summary>
    [JsonPropertyName("popupWhenNoAuth")]
    public bool? PopupWhenNoAuth { get; set; }

    /// <summary>Optional word count for ASCII object (default 10 words = 20 chars).</summary>
    [JsonPropertyName("wordCount")]
    public int? WordCount { get; set; }

    /// <summary>Optional set_bit switch mode: on | off | toggle | momentary.</summary>
    [JsonPropertyName("switchMode")]
    public string? SwitchMode { get; set; }

    /// <summary>Optional minimum hold/press time in seconds (最短按压时间, e.g. 2.0 for 2s; supports 0.1..0.9 and 1..60s).</summary>
    [JsonPropertyName("holdTimeSec")]
    public double? HoldTimeSec { get; set; }

    /// <summary>Optional separate write device for toggle_switch (读取/写入使用不同的地址). Defaults to device.</summary>
    [JsonPropertyName("writeDevice")]
    public string? WriteDevice { get; set; }

    /// <summary>Optional separate write address type for toggle_switch (LB | BOOL | SYMBOL).</summary>
    [JsonPropertyName("writeAddrType")]
    public string? WriteAddrType { get; set; }

    /// <summary>Optional separate write address/tag for toggle_switch. When set, enables separate read/write addresses.</summary>
    [JsonPropertyName("writeAddress")]
    public string? WriteAddress { get; set; }

    /// <summary>Optional security enable-condition device (安全 -> 开启/关闭：使用寄存器状态/数值).</summary>
    [JsonPropertyName("enableDevice")]
    public string? EnableDevice { get; set; }

    /// <summary>Optional security enable-condition address type (LB | BOOL | SYMBOL).</summary>
    [JsonPropertyName("enableAddrType")]
    public string? EnableAddrType { get; set; }

    /// <summary>Optional security enable-condition address/tag. When set, enables register interlock.</summary>
    [JsonPropertyName("enableAddress")]
    public string? EnableAddress { get; set; }

    /// <summary>Security enable-condition trigger polarity: false = enable when ON (default), true = enable when OFF.</summary>
    [JsonPropertyName("enableWhenOff")]
    public bool EnableWhenOff { get; set; } = false;

    /// <summary>Behavior when security enable-condition is not met: hide (default) | gray | disable.</summary>
    [JsonPropertyName("disableBehavior")]
    public string? DisableBehavior { get; set; }

    /// <summary>Disable input keypad (display-only Numeric Display using numeric_ro.bin).</summary>
    [JsonPropertyName("readOnly")]
    public bool ReadOnly { get; set; } = false;

    /// <summary>Target window ID for func_key (e.g. 10..16, 70, 108).</summary>
    [JsonPropertyName("targetWindow")]
    public int? TargetWindow { get; set; }

    /// <summary>Function key mode: change | common | popup | close | back (default change).</summary>
    [JsonPropertyName("funcMode")]
    public string? FuncMode { get; set; }

    /// <summary>State labels for word_lamp / word_switch (2..64 states, e.g. ["停机","待机","运行","报警"]).</summary>
    [JsonPropertyName("states")]
    public List<string>? States { get; set; }

    /// <summary>Optional per-state text colors for word_lamp / word_switch (hex RGB list matching states).</summary>
    [JsonPropertyName("stateTextColors")]
    public List<string>? StateTextColors { get; set; }

    /// <summary>Selectable option labels for option_list (1..64 items, e.g. ["配方 1","配方 2","配方 3"]).</summary>
    [JsonPropertyName("items")]
    public List<string>? Items { get; set; }

    /// <summary>Display style for option_list: dropdown (default, 下拉式选单) | list (清单).</summary>
    [JsonPropertyName("listStyle")]
    public string? ListStyle { get; set; }

    /// <summary>Background fill color for option_list (hex RGB, e.g. #0F1B2D; defaults to fillColor or #0F1B2D).</summary>
    [JsonPropertyName("bgColor")]
    public string? BgColor { get; set; }

    /// <summary>Whether to keep prototype bitmap picture (default false for clean flat UI).</summary>
    [JsonPropertyName("usePicture")]
    public bool UsePicture { get; set; } = false;

    /// <summary>Optional custom template name in the templates/ directory.</summary>
    [JsonPropertyName("template")]
    public string? Template { get; set; }
}

public sealed class EbEventRow
{
    [JsonPropertyName("category")]
    public int Category { get; set; } = 0;

    /// <summary>Low | Middle | High | Emergency</summary>
    [JsonPropertyName("priority")]
    public string Priority { get; set; } = "High";

    /// <summary>Bit | Word</summary>
    [JsonPropertyName("addressType")]
    public string AddressType { get; set; } = "Bit";

    [JsonPropertyName("device")]
    public string Device { get; set; } = "Local HMI";

    /// <summary>LB | LW | BOOL | INT | etc.</summary>
    [JsonPropertyName("deviceType")]
    public string DeviceType { get; set; } = "LB";

    [JsonPropertyName("address")]
    public string Address { get; set; } = "0";

    /// <summary>bt: 1 | bt: 0 | wd: == | wd: <> | wd: ></summary>
    [JsonPropertyName("condition")]
    public string Condition { get; set; } = "bt: 1";

    [JsonPropertyName("triggerValue")]
    public string TriggerValue { get; set; } = "0";

    [JsonPropertyName("content")]
    public string Content { get; set; } = "";

    /// <summary>RGB colon format "R:G:B" or hex "#RRGGBB".</summary>
    [JsonPropertyName("color")]
    public string Color { get; set; } = "#FF5C5C";

    [JsonPropertyName("font")]
    public string Font { get; set; } = "黑体";

    [JsonPropertyName("ackValue")]
    public int AckValue { get; set; } = 0;
}

public sealed class EbLabelRow
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("states")]
    public List<string> States { get; set; } = [];
}

public sealed class EbKvxTagRow
{
    [JsonPropertyName("module")]
    public string Module { get; set; } = "";

    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("dataType")]
    public string DataType { get; set; } = "BOOL";

    [JsonPropertyName("device")]
    public string Device { get; set; } = "";

    [JsonPropertyName("initialValue")]
    public string InitialValue { get; set; } = "";

    [JsonPropertyName("retain")]
    public bool Retain { get; set; } = false;

    [JsonPropertyName("constant")]
    public bool Constant { get; set; } = false;

    [JsonPropertyName("comment")]
    public string Comment { get; set; } = "";
}
