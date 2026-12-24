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

    /// <summary>The time limit while long transmissions are allowed from the dashboard, as for WSPR.</summary>
    public int TransmitLongSeconds { get; init; }

    /// <summary>The Tapo account, the strip's address and the name of the PSU's socket. All four, or no PSU control.</summary>
    public string? TapoUser { get; init; }
    public string? TapoPassword { get; init; }
    public string? TapoHost { get; init; }
    public string? TapoSocket { get; init; }

    public bool PsuConfigured => TapoUser is not null && TapoPassword is not null && TapoHost is not null && TapoSocket is not null;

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
            TransmitMaximumSeconds = Math.Clamp(ReadInt("SCULAN101_TX_MAX_SECONDS", 20), 1, 300),
            TransmitLongSeconds = Math.Clamp(ReadInt("SCULAN101_TX_LONG_SECONDS", 180), 1, 300),
            TapoUser = ReadString("SCULAN101_TAPO_USER"),
            TapoPassword = ReadString("SCULAN101_TAPO_PASSWORD"),
            TapoHost = ReadString("SCULAN101_TAPO_HOST"),
            TapoSocket = ReadString("SCULAN101_TAPO_SOCKET"),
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
