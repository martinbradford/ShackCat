namespace ScuLan101.Server;

/// <summary>
/// Machine-specific settings, read only from environment variables so nothing
/// host-dependent is committed. See the root README for the list.
/// </summary>
internal sealed class ServerSettings
{
    public string? CatPort { get; init; }
    public int CatBaud { get; init; }
    public string? AudioDevice { get; init; }
    public string? PicoPort { get; init; }
    public int ListenPort { get; init; }
    public int WebPort { get; init; }
    public int RigctlPort { get; init; }
    public int RawCatPort { get; init; }

    /// <summary>Where the server keeps its own files, such as the dashboard's password.</summary>
    public string DataFolder { get; init; } = "";

    /// <summary>Whether transmit starts unlocked: only if this is exactly "1". The dashboard can change it afterwards.</summary>
    public bool TransmitEnabled { get; init; }

    public string? TransmitAudioDevice { get; init; }
    public int TransmitMaximumWatts { get; init; }
    public int TransmitMaximumSeconds { get; init; }

    public static ServerSettings FromEnvironment()
    {
        return new ServerSettings
        {
            CatPort = ReadString("SCULAN101_CAT_PORT"),
            CatBaud = ReadInt("SCULAN101_CAT_BAUD", 38400),
            AudioDevice = ReadString("SCULAN101_AUDIO_DEVICE"),
            PicoPort = ReadString("SCULAN101_PICO_PORT"),
            ListenPort = ReadInt("SCULAN101_LISTEN_PORT", 0),
            WebPort = ReadInt("SCULAN101_WEB_PORT", 8080),
            RigctlPort = ReadInt("SCULAN101_RIGCTL_PORT", 4532),
            RawCatPort = ReadInt("SCULAN101_RAW_CAT_PORT", 4534),
            DataFolder = ReadString("SCULAN101_DATA_FOLDER") ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "sculan101"),
            TransmitEnabled = ReadString("SCULAN101_TX_ENABLE") == "1",
            TransmitAudioDevice = ReadString("SCULAN101_TX_AUDIO_DEVICE") ?? ReadString("SCULAN101_AUDIO_DEVICE"),
            TransmitMaximumWatts = Math.Clamp(ReadInt("SCULAN101_TX_MAX_WATTS", 5), 5, 100),
            TransmitMaximumSeconds = Math.Clamp(ReadInt("SCULAN101_TX_MAX_SECONDS", 15), 1, 300),
        };
    }

    private static string? ReadString(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static int ReadInt(string name, int defaultValue)
    {
        string? value = ReadString(name);
        return int.TryParse(value, out int parsed) ? parsed : defaultValue;
    }
}
