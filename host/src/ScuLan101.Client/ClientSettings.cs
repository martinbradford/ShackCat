using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ScuLan101.Protocol;
using ScuLan101.Spectrum;

namespace ScuLan101.Client;

/// <summary>
/// This PC's settings, kept in the Windows user's environment variables like the rest of
/// the project's machine-specific settings. The window saves changes back to them.
/// </summary>
/// <remarks>Every public property here is also part of a saved profile (<see cref="ClientProfiles"/>).</remarks>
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
    private const string ChannelName = "SCULAN101_RX_CHANNEL";
    private const string SpectrumReceiversName = "SCULAN101_SPECTRUM_RECEIVER";
    private const string SpectrumEveryName = "SCULAN101_SPECTRUM_EVERY";
    private const string SpectrumAutomaticName = "SCULAN101_SPECTRUM_AUTO";
    private const string SpectrumFloorName = "SCULAN101_SPECTRUM_FLOOR";
    private const string SpectrumRangeName = "SCULAN101_SPECTRUM_RANGE";
    private const string SpectrumSmoothName = "SCULAN101_SPECTRUM_SMOOTH";
    private const string SpectrumAudioName = "SCULAN101_SPECTRUM_AUDIO";

    public const int MaximumSilenceMs = 10000;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, false) },
    };

    public string Server { get; set; } = "";
    public string OutputDevice { get; set; } = "";
    public string TransmitInput { get; set; } = "";
    /// <summary>This program's end of a pair of virtual COM ports, or empty.</summary>
    public string CatComPort { get; set; } = "";

    /// <summary>The Pi's TCP port for raw CAT.</summary>
    public int RawCatPort { get; set; }

    /// <summary>Which of the radio's receive channels to play.</summary>
    public ChannelChoice Channel { get; set; }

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

    /// <summary>Which receivers the spectrum window shows.</summary>
    public SpectrumReceivers SpectrumReceivers { get; set; }

    /// <summary>1 for all 25 rows a second, 2 for every other one and so on.</summary>
    public int SpectrumEvery { get; set; }

    /// <summary>The spectrum follows the noise floor, instead of using <see cref="SpectrumFloor"/>.</summary>
    public bool SpectrumAutomatic { get; set; }

    public int SpectrumFloor { get; set; }
    public int SpectrumRange { get; set; }
    public bool SpectrumSmooth { get; set; }

    /// <summary>The spectrum window also shows the audio spectrum, which takes more of the network.</summary>
    public bool SpectrumAudio { get; set; }

    public static ClientSettings Load()
    {
        ClientSettings settings = new()
        {
            Server = Environment.GetEnvironmentVariable(ServerName)?.Trim() ?? "",
            OutputDevice = Environment.GetEnvironmentVariable(OutputName) ?? "",
            TransmitInput = Environment.GetEnvironmentVariable(TransmitInputName) ?? "",
            CatComPort = Environment.GetEnvironmentVariable(CatComPortName)?.Trim() ?? "",
            RawCatPort = int.TryParse(Environment.GetEnvironmentVariable(RawCatPortName), out int rawCatPort) ? rawCatPort : 4534,
            Channel = Environment.GetEnvironmentVariable(ChannelName)?.Trim().ToUpperInvariant() switch
            {
                "RIGHT" => ChannelChoice.Right,
                "BOTH" => ChannelChoice.Both,
                _ => ChannelChoice.Left,
            },
            Link = string.Equals(Environment.GetEnvironmentVariable(LinkName)?.Trim(), "udp", StringComparison.OrdinalIgnoreCase)
                ? AudioLink.Udp
                : AudioLink.Tcp,
            ReceiveFormat = LoadFormat(ReceiveFormatName),
            TransmitFormat = LoadFormat(TransmitFormatName),
            SkipSilence = Environment.GetEnvironmentVariable(SkipSilenceName)?.Trim() != "0",
            BufferMs = int.TryParse(Environment.GetEnvironmentVariable(BufferName), out int milliseconds)
                ? milliseconds
                : 60,
            AcceptedSilenceMs = int.TryParse(Environment.GetEnvironmentVariable(SilenceName), out int silence)
                ? silence
                : 500,
            SmallestMs = int.TryParse(Environment.GetEnvironmentVariable(SmallestName), out int smallest)
                ? smallest
                : 40,
            RepeatMs = int.TryParse(Environment.GetEnvironmentVariable(RepeatName), out int repeat)
                ? repeat
                : 80,
            AutomaticBuffer = Environment.GetEnvironmentVariable(AutomaticName)?.Trim() != "0",
            SpectrumReceivers = Environment.GetEnvironmentVariable(SpectrumReceiversName)?.Trim().ToUpperInvariant() switch
            {
                "SUB" => SpectrumReceivers.Sub,
                "BOTH" => SpectrumReceivers.Both,
                _ => SpectrumReceivers.Main,
            },
            SpectrumEvery = LoadNumber(SpectrumEveryName, 1),
            SpectrumAutomatic = Environment.GetEnvironmentVariable(SpectrumAutomaticName)?.Trim() != "0",
            SpectrumFloor = LoadNumber(SpectrumFloorName, 60),
            SpectrumRange = LoadNumber(SpectrumRangeName, 120),
            SpectrumSmooth = Environment.GetEnvironmentVariable(SpectrumSmoothName)?.Trim() != "0",
            SpectrumAudio = Environment.GetEnvironmentVariable(SpectrumAudioName)?.Trim() == "1",
        };
        settings.KeepInRange();
        return settings;
    }

    public JsonObject ToJson()
    {
        return JsonSerializer.SerializeToNode(this, _json)!.AsObject();
    }

    /// <summary>
    /// A copy of these settings, changed to the saved ones. A setting that was added to the
    /// program after they were saved keeps its present value.
    /// </summary>
    public ClientSettings With(JsonObject saved)
    {
        JsonObject merged = ToJson();
        foreach (KeyValuePair<string, JsonNode?> setting in saved)
        {
            if (setting.Value is not null && merged.ContainsKey(setting.Key))
            {
                merged[setting.Key] = setting.Value.DeepClone();
            }
        }

        ClientSettings settings = merged.Deserialize<ClientSettings>(_json)!;
        settings.KeepInRange();
        return settings;
    }

    /// <summary>The variables and the profiles can both be edited by hand.</summary>
    private void KeepInRange()
    {
        RawCatPort = Math.Clamp(RawCatPort, 1, 65535);
        BufferMs = Math.Clamp(BufferMs, 20, 500);
        AcceptedSilenceMs = Math.Clamp(AcceptedSilenceMs, 0, MaximumSilenceMs);
        SmallestMs = Math.Clamp(SmallestMs, 40, 500);
        RepeatMs = Math.Clamp(RepeatMs, AudioPacket.ShortestRepeatMs, AudioPacket.LongestRepeatMs);
        SpectrumEvery = Math.Clamp(SpectrumEvery, 1, SpectrumClient.MaximumEvery);
        SpectrumFloor = Math.Clamp(SpectrumFloor, 0, SpectrumPicture.HighestFloor);
        SpectrumRange = Math.Clamp(SpectrumRange, SpectrumPicture.SmallestRange, SpectrumPicture.LargestRange);
    }

    public void Save()
    {
        SaveOne(ServerName, Server);
        SaveOne(OutputName, OutputDevice);
        SaveOne(TransmitInputName, TransmitInput);
        SaveOne(CatComPortName, CatComPort);
        SaveOne(RawCatPortName, RawCatPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(ChannelName, Channel.ToString().ToLowerInvariant());
        SaveOne(AutomaticName, AutomaticBuffer ? "1" : "0");
        SaveOne(LinkName, Link == AudioLink.Udp ? "udp" : "tcp");
        SaveOne(ReceiveFormatName, ReceiveFormat == AudioFormat.Narrow ? "narrow" : "full");
        SaveOne(TransmitFormatName, TransmitFormat == AudioFormat.Narrow ? "narrow" : "full");
        SaveOne(SkipSilenceName, SkipSilence ? "1" : "0");
        SaveOne(SilenceName, AcceptedSilenceMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SmallestName, SmallestMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(RepeatName, RepeatMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(BufferName, BufferMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SpectrumReceiversName, SpectrumReceivers.ToString().ToLowerInvariant());
        SaveOne(SpectrumEveryName, SpectrumEvery.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SpectrumAutomaticName, SpectrumAutomatic ? "1" : "0");
        SaveOne(SpectrumFloorName, SpectrumFloor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SpectrumRangeName, SpectrumRange.ToString(System.Globalization.CultureInfo.InvariantCulture));
        SaveOne(SpectrumSmoothName, SpectrumSmooth ? "1" : "0");
        SaveOne(SpectrumAudioName, SpectrumAudio ? "1" : "0");
    }

    private static int LoadNumber(string name, int usual)
    {
        return int.TryParse(Environment.GetEnvironmentVariable(name), out int number) ? number : usual;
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
