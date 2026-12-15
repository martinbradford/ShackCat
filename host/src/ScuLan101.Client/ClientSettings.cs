using ScuLan101.Protocol;

namespace ScuLan101.Client;

/// <summary>
/// This PC's settings, kept in the Windows user's environment variables like the rest of
/// the project's machine-specific settings. The window saves changes back to them.
/// </summary>
internal sealed class ClientSettings
{
    private const string ServerName = "SCULAN101_SERVER";
    private const string OutputName = "SCULAN101_OUTPUT_DEVICE";
    private const string TransmitInputName = "SCULAN101_TX_INPUT_DEVICE";
    private const string AutomaticName = "SCULAN101_BUFFER_AUTO";
    private const string LinkName = "SCULAN101_AUDIO_LINK";
    private const string ReceiveFormatName = "SCULAN101_RX_FORMAT";
    private const string TransmitFormatName = "SCULAN101_TX_FORMAT";
    private const string SkipSilenceName = "SCULAN101_TX_SKIP_SILENCE";
    private const string SilenceName = "SCULAN101_BUFFER_SILENCE_MS";
    private const string SmallestName = "SCULAN101_BUFFER_MIN_MS";
    private const string RepeatName = "SCULAN101_REPEAT_MS";
    private const string CatComPortName = "SCULAN101_CAT_COM_PORT";
    private const string RawCatPortName = "SCULAN101_RAW_CAT_PORT";
    private const string BufferName = "SCULAN101_BUFFER_MS";

    public const int MaximumSilenceMs = 10000;

    public string Server { get; set; } = "";
    public string OutputDevice { get; set; } = "";
    public string TransmitInput { get; set; } = "";
    /// <summary>This program's end of a pair of virtual COM ports, or empty.</summary>
    public string CatComPort { get; set; } = "";

    /// <summary>The Pi's TCP port for raw CAT.</summary>
    public int RawCatPort { get; init; }

    public AudioLink Link { get; set; }
    public AudioFormat ReceiveFormat { get; set; }
    public AudioFormat TransmitFormat { get; set; }

    /// <summary>Send transmit audio only while there is sound, not all the time.</summary>
    public bool SkipSilence { get; set; }
    public int BufferMs { get; set; }

    /// <summary>Silence the automatic receive buffer may allow in 10 minutes, in milliseconds.</summary>
    public int AcceptedSilenceMs { get; set; }

    public bool AutomaticBuffer { get; set; }

    /// <summary>The automatic receive buffer never goes below this.</summary>
    public int SmallestMs { get; set; }

    /// <summary>How far behind each received block its repeat should be, over UDP.</summary>
    public int RepeatMs { get; set; }

    public static ClientSettings Load()
    {
        return new ClientSettings
        {
            Server = Environment.GetEnvironmentVariable(ServerName)?.Trim() ?? "",
            OutputDevice = Environment.GetEnvironmentVariable(OutputName) ?? "",
            TransmitInput = Environment.GetEnvironmentVariable(TransmitInputName) ?? "",
            CatComPort = Environment.GetEnvironmentVariable(CatComPortName)?.Trim() ?? "",
            RawCatPort = int.TryParse(Environment.GetEnvironmentVariable(RawCatPortName), out int rawCatPort) ? rawCatPort : 4534,
            Link = string.Equals(Environment.GetEnvironmentVariable(LinkName)?.Trim(), "udp", StringComparison.OrdinalIgnoreCase)
                ? AudioLink.Udp
                : AudioLink.Tcp,
            ReceiveFormat = LoadFormat(ReceiveFormatName),
            TransmitFormat = LoadFormat(TransmitFormatName),
            SkipSilence = Environment.GetEnvironmentVariable(SkipSilenceName)?.Trim() != "0",
            BufferMs = int.TryParse(Environment.GetEnvironmentVariable(BufferName), out int milliseconds)
                ? Math.Clamp(milliseconds, 20, 500)
                : 60,
            AcceptedSilenceMs = int.TryParse(Environment.GetEnvironmentVariable(SilenceName), out int silence)
                ? Math.Clamp(silence, 0, MaximumSilenceMs)
                : 500,
            SmallestMs = int.TryParse(Environment.GetEnvironmentVariable(SmallestName), out int smallest)
                ? Math.Clamp(smallest, 40, 500)
                : 40,
            RepeatMs = int.TryParse(Environment.GetEnvironmentVariable(RepeatName), out int repeat)
                ? Math.Clamp(repeat, AudioPacket.ShortestRepeatMs, AudioPacket.LongestRepeatMs)
                : 80,
            AutomaticBuffer = Environment.GetEnvironmentVariable(AutomaticName)?.Trim() != "0",
        };
    }

    public void Save()
    {
        SaveOne(ServerName, Server);
        SaveOne(OutputName, OutputDevice);
        SaveOne(TransmitInputName, TransmitInput);
        SaveOne(CatComPortName, CatComPort);
        SaveOne(AutomaticName, AutomaticBuffer ? "1" : "0");
        SaveOne(LinkName, Link == AudioLink.Udp ? "udp" : "tcp");
        SaveOne(ReceiveFormatName, ReceiveFormat == AudioFormat.Narrow ? "narrow" : "full");
        SaveOne(TransmitFormatName, TransmitFormat == AudioFormat.Narrow ? "narrow" : "full");
        SaveOne(SkipSilenceName, SkipSilence ? "1" : "0");
        SaveOne(SilenceName, AcceptedSilenceMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SmallestName, SmallestMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(RepeatName, RepeatMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(BufferName, BufferMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    private static AudioFormat LoadFormat(string name)
    {
        return string.Equals(Environment.GetEnvironmentVariable(name)?.Trim(), "narrow", StringComparison.OrdinalIgnoreCase)
            ? AudioFormat.Narrow
            : AudioFormat.Full;
    }

    private static void SaveOne(string name, string value)
    {
        // Writing a user variable notifies every open program, so only do it for a change.
        if (Environment.GetEnvironmentVariable(name) != value)
        {
            Environment.SetEnvironmentVariable(name, value);
            Environment.SetEnvironmentVariable(name, value, EnvironmentVariableTarget.User);
        }
    }
}
