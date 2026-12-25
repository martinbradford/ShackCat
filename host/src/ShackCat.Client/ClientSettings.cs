using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ShackCat.Protocol;
using ShackCat.Spectrum;

namespace ShackCat.Client;

/// <summary>
/// This PC's settings, kept in the Windows user's environment variables like the rest of
/// the project's machine-specific settings. The window saves changes back to them.
/// </summary>
/// <remarks>Every public property here is also part of a saved profile (<see cref="ClientProfiles"/>).</remarks>
internal sealed class ClientSettings
{
    private const string ServerName = "SHACKCAT_SERVER";
    private const string OutputName = "SHACKCAT_OUTPUT_DEVICE";
    private const string TransmitInputName = "SHACKCAT_TX_INPUT_DEVICE";
    private const string AutomaticName = "SHACKCAT_BUFFER_AUTO";
    private const string LinkName = "SHACKCAT_AUDIO_LINK";
    private const string ReceiveFormatName = "SHACKCAT_RX_FORMAT";
    private const string TransmitFormatName = "SHACKCAT_TX_FORMAT";
    private const string SkipSilenceName = "SHACKCAT_TX_SKIP_SILENCE";
    private const string SilenceName = "SHACKCAT_BUFFER_SILENCE_MS";
    private const string SmallestName = "SHACKCAT_BUFFER_MIN_MS";
    private const string RepeatName = "SHACKCAT_REPEAT_MS";
    private const string CatComPortName = "SHACKCAT_CAT_COM_PORT";
    private const string RawCatPortName = "SHACKCAT_RAW_CAT_PORT";
    private const string BufferName = "SHACKCAT_BUFFER_MS";
    private const string ChannelName = "SHACKCAT_RX_CHANNEL";
    private const string SpectrumReceiversName = "SHACKCAT_SPECTRUM_RECEIVER";
    private const string SpectrumEveryName = "SHACKCAT_SPECTRUM_EVERY";
    private const string SpectrumAutomaticName = "SHACKCAT_SPECTRUM_AUTO";
    private const string SpectrumFloorName = "SHACKCAT_SPECTRUM_FLOOR";
    private const string SpectrumRangeName = "SHACKCAT_SPECTRUM_RANGE";
    private const string SpectrumSmoothName = "SHACKCAT_SPECTRUM_SMOOTH";
    private const string SpectrumAudioName = "SHACKCAT_SPECTRUM_AUDIO";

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
        bool changed = false;
        changed |= SaveOne(ServerName, Server);
        changed |= SaveOne(OutputName, OutputDevice);
        changed |= SaveOne(TransmitInputName, TransmitInput);
        changed |= SaveOne(CatComPortName, CatComPort);
        changed |= SaveOne(RawCatPortName, RawCatPort.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(ChannelName, Channel.ToString().ToLowerInvariant());
        changed |= SaveOne(AutomaticName, AutomaticBuffer ? "1" : "0");
        changed |= SaveOne(LinkName, Link == AudioLink.Udp ? "udp" : "tcp");
        changed |= SaveOne(ReceiveFormatName, ReceiveFormat == AudioFormat.Narrow ? "narrow" : "full");
        changed |= SaveOne(TransmitFormatName, TransmitFormat == AudioFormat.Narrow ? "narrow" : "full");
        changed |= SaveOne(SkipSilenceName, SkipSilence ? "1" : "0");
        changed |= SaveOne(SilenceName, AcceptedSilenceMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(SmallestName, SmallestMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(RepeatName, RepeatMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(BufferName, BufferMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(SpectrumReceiversName, SpectrumReceivers.ToString().ToLowerInvariant());
        changed |= SaveOne(SpectrumEveryName, SpectrumEvery.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(SpectrumAutomaticName, SpectrumAutomatic ? "1" : "0");
        changed |= SaveOne(SpectrumFloorName, SpectrumFloor.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(SpectrumRangeName, SpectrumRange.ToString(System.Globalization.CultureInfo.InvariantCulture));
        changed |= SaveOne(SpectrumSmoothName, SpectrumSmooth ? "1" : "0");
        changed |= SaveOne(SpectrumAudioName, SpectrumAudio ? "1" : "0");
        if (changed)
        {
            UserVariables.Announce();
        }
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

    /// <summary>Returns false if there was nothing to change.</summary>
    private static bool SaveOne(string name, string value)
    {
        // Windows leaves out an empty variable when it starts a program.
        if ((Environment.GetEnvironmentVariable(name) ?? "") == value)
        {
            return false;
        }

        UserVariables.Set(name, value);
        return true;
    }
}
