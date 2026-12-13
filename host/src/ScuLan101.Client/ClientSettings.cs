namespace ScuLan101.Client;

/// <summary>
/// This PC's settings, kept in the Windows user's environment variables like the rest of
/// the project's machine-specific settings. The window saves changes back to them.
/// </summary>
internal sealed class ClientSettings
{
    private const string ServerName = "SCULAN101_SERVER";
    private const string OutputName = "SCULAN101_OUTPUT_DEVICE";
    private const string BufferName = "SCULAN101_BUFFER_MS";

    public string Server { get; set; } = "";
    public string OutputDevice { get; set; } = "";
    public int BufferMs { get; set; }

    public static ClientSettings Load()
    {
        return new ClientSettings
        {
            Server = Environment.GetEnvironmentVariable(ServerName)?.Trim() ?? "",
            OutputDevice = Environment.GetEnvironmentVariable(OutputName) ?? "",
            BufferMs = int.TryParse(Environment.GetEnvironmentVariable(BufferName), out int milliseconds)
                ? Math.Clamp(milliseconds, 20, 500)
                : 60,
        };
    }

    public void Save()
    {
        SaveOne(ServerName, Server);
        SaveOne(OutputName, OutputDevice);
        SaveOne(BufferName, BufferMs.ToString(System.Globalization.CultureInfo.InvariantCulture));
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
