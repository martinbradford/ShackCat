namespace ShackCat.Server;

/// <summary>
/// Machine-specific settings, read only from environment variables so nothing
/// host-dependent is committed. See the root README for the list.
/// </summary>
internal sealed class ServerSettings
{
    public string? CatPort { get; init; }
    public int CatBaud { get; init; }

    /// <summary>Whether to ask the radio for its status all the time, as before, instead of relying on its own reports.</summary>
    public bool CatPolling { get; init; }

    public string? AudioDevice { get; init; }
    public string? PicoPort { get; init; }

    /// <summary>Whether the Pico is on the GPIO header's serial link, rather than USB.</summary>
    public bool PicoSerialLink { get; init; }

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
            CatPort = ReadString("SHACKCAT_CAT_PORT"),
            CatBaud = ReadInt("SHACKCAT_CAT_BAUD", 38400),
            CatPolling = ReadString("SHACKCAT_CAT_POLLING") == "1",
            AudioDevice = ReadString("SHACKCAT_AUDIO_DEVICE"),
            PicoPort = ReadString("SHACKCAT_PICO_PORT"),
            PicoSerialLink = string.Equals(ReadString("SHACKCAT_PICO_LINK"), "serial", StringComparison.OrdinalIgnoreCase),
            ListenPort = ReadInt("SHACKCAT_LISTEN_PORT", 0),
            WebPort = ReadInt("SHACKCAT_WEB_PORT", 8080),
            RigctlPort = ReadInt("SHACKCAT_RIGCTL_PORT", 4532),
            RawCatPort = ReadInt("SHACKCAT_RAW_CAT_PORT", 4534),
            DataFolder = ReadString("SHACKCAT_DATA_FOLDER") ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "shackcat"),
            TransmitEnabled = ReadString("SHACKCAT_TX_ENABLE") == "1",
            TransmitAudioDevice = ReadString("SHACKCAT_TX_AUDIO_DEVICE") ?? ReadString("SHACKCAT_AUDIO_DEVICE"),
            TransmitMaximumWatts = Math.Clamp(ReadInt("SHACKCAT_TX_MAX_WATTS", 5), 5, 100),
            TransmitMaximumSeconds = Math.Clamp(ReadInt("SHACKCAT_TX_MAX_SECONDS", 20), 1, 300),
            TransmitLongSeconds = Math.Clamp(ReadInt("SHACKCAT_TX_LONG_SECONDS", 180), 1, 300),
            TapoUser = ReadString("SHACKCAT_TAPO_USER"),
            TapoPassword = ReadString("SHACKCAT_TAPO_PASSWORD"),
            TapoHost = ReadString("SHACKCAT_TAPO_HOST"),
            TapoSocket = ReadString("SHACKCAT_TAPO_SOCKET"),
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
