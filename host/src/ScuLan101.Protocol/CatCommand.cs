namespace ScuLan101.Protocol;

/// <summary>What the Pi must do with a Yaesu CAT command from a program.</summary>
public enum CatAction
{
    /// <summary>Not passed on: it could transmit, cut the CAT link or reset the radio, or it isn't in the manual.</summary>
    Refuse,

    /// <summary>Asks the radio something. Safe at any time.</summary>
    Read,

    /// <summary>Changes something that can't disturb a transmission.</summary>
    SetAnytime,

    /// <summary>Changes something that must wait until the radio isn't transmitting.</summary>
    SetWhileIdle,

    Key,
    Unkey,
    ReadTransmit,
    SwitchOn,
    SwitchOff,

    /// <summary>Whether this program gets the radio's reports of its own changes. The Pi keeps this for each program.</summary>
    AutomaticReportsOn,
    AutomaticReportsOff,
    ReadAutomaticReports,
}

/// <summary>
/// One command of the FTdx101D's CAT language, without its semicolon, and the rules for it.
/// Commands that aren't in Yaesu's CAT manual (1912-D) are refused, so that an unknown one
/// can't get round the transmit lock.
/// </summary>
public static class CatCommand
{
    /// <summary>Longer than the longest real command, a memory or keyer text.</summary>
    public const int MaximumLength = 80;

    /// <summary>The radio's answer to a command that it doesn't accept.</summary>
    public const string Rejected = "?;";

    // Each command with the number of characters that make it a question, or - if it can't ask.
    private static readonly Dictionary<string, int> _questionLengths = ReadTable("""
        AB- AC0 AG1 AI0 AM- AN1 AO0 BA- BC1 BD- BI0 BM- BP2 BS- BU- BY0 CH- CN2 CO2 CS0 CT1 DA0 DN- DT1 ED- EM2 EN- EU-
        EX6 FA0 FB0 FN0 FR0 FS0 FT0 GT1 ID0 IF0 IS1 KM1 KP0 KR0 KS0 KY- LK0 LM1 MA- MB- MC0 MD1 MG0 ML1 MR3 MS0 MT3 MW-
        MX0 NA1 NB1 NL1 NR1 OI0 OS1 PA1 PB1 PC0 PL0 PR1 PS0 QI- QR- QS- RA1 RC- RD- RF1 RG1 RI1 RL1 RM1 RS0 RT0 RU- SC0
        SD0 SF1 SH1 SM1 SQ1 SS2 ST0 SV- SY0 TX0 UL0 UP- VD0 VG0 VM- VS0 VT1 VX0 XT0 ZI-
        """);

    private static readonly HashSet<string> _setAnytime =
    [
        "AG", "AO", "BC", "BP", "CO", "DA", "IS", "KP", "KS", "LK", "MG", "ML", "MS", "NB", "NL", "NR", "PC", "PL", "PR",
        "RG", "RL", "SD", "SH", "SQ", "SS", "VD", "VG",
    ];

    // Menu items that could key the radio from a serial line, cut the CAT link, or switch
    // off the radio's own transmit time-out timer.
    private static readonly HashSet<string> _guardedMenus =
    [
        "010114", "010215", "010314", "010416", // RPTT SELECT for SSB, AM, FM and data
        "020115", // PC KEYING
        "030111", "030112", "030113", // CAT RATE, CAT TIME OUT TIMER, CAT RTS
        "030118", // TX TIME OUT TIMER
    ];

    /// <summary>The radio takes either case in a name, but the rest may be a text.</summary>
    public static string Normalise(string command)
    {
        command = command.TrimStart('\r', '\n', ' ', '\0');
        return command.Length < 2 ? command : command[..2].ToUpperInvariant() + command[2..];
    }

    /// <summary>Decides on a normalised command.</summary>
    public static CatAction Classify(string command)
    {
        if (command.Length is < 2 or > MaximumLength || command.Any(c => c is < ' ' or > '~')
            || !_questionLengths.TryGetValue(command[..2], out int questionLength))
        {
            return CatAction.Refuse;
        }

        string name = command[..2];
        string value = command[2..];
        bool asks = value.Length == questionLength;
        return name switch
        {
            "TX" => asks ? CatAction.ReadTransmit : value == "0" ? CatAction.Unkey : value == "1" ? CatAction.Key : CatAction.Refuse,
            "AI" => asks ? CatAction.ReadAutomaticReports : value == "1" ? CatAction.AutomaticReportsOn : value == "0" ? CatAction.AutomaticReportsOff : CatAction.Refuse,
            "PS" => asks ? CatAction.Read : value == "1" ? CatAction.SwitchOn : value == "0" ? CatAction.SwitchOff : CatAction.Refuse,

            // MOX and VOX transmit, and so does starting the antenna tuner.
            "MX" or "VX" => asks ? CatAction.Read : value == "0" ? CatAction.SetWhileIdle : CatAction.Refuse,
            "AC" => asks ? CatAction.Read : value is "000" or "001" ? CatAction.SetWhileIdle : CatAction.Refuse,

            // These play a stored Morse, data or voice message on the air.
            "KY" or "EN" => CatAction.Refuse,
            "PB" => asks ? CatAction.Read : value is ['0', '0'] ? CatAction.SetWhileIdle : CatAction.Refuse,
            "EX" => ClassifyMenu(value),
            _ => asks ? CatAction.Read : _setAnytime.Contains(name) ? CatAction.SetAnytime : CatAction.SetWhileIdle,
        };
    }

    private static CatAction ClassifyMenu(string value)
    {
        // Group 05 holds the resets, SD card format and firmware update, where a bare item
        // number may be enough to start it.
        return value.Length < 6 || !value[..6].All(char.IsAsciiDigit) || value.StartsWith("05", StringComparison.Ordinal)
            ? CatAction.Refuse
            : value.Length == 6 ? CatAction.Read
            : _guardedMenus.Contains(value[..6]) ? CatAction.Refuse
            : CatAction.SetWhileIdle;
    }

    private static Dictionary<string, int> ReadTable(string table)
    {
        return table.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .ToDictionary(entry => entry[..2], entry => entry[2] == '-' ? -1 : entry[2] - '0');
    }
}
