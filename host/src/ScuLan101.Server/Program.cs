namespace ScuLan101.Server;

internal static class Program
{
    private static int Main(string[] args)
    {
        // Placeholder entry point. Planned responsibilities:
        //   - read spectrum frames from the Pico 2W
        //   - bridge CAT (USB serial) and bi-directional audio (USB audio) to the FTdx101D
        //   - serve SCU-LAN10-compatible clients such as 101Cats over the network
        string version = typeof(Program).Assembly.GetName().Version?.ToString() ?? "0.0.0";
        ServerSettings settings = ServerSettings.FromEnvironment();
        Console.WriteLine($"SCU-LAN101 server {version}: not yet implemented.");
        Console.WriteLine($"  CAT port     : {settings.CatPort ?? "(SCULAN101_CAT_PORT not set)"} @ {settings.CatBaud}");
        Console.WriteLine($"  Audio device : {settings.AudioDevice ?? "(SCULAN101_AUDIO_DEVICE not set)"}");
        Console.WriteLine($"  Pico port    : {settings.PicoPort ?? "(SCULAN101_PICO_PORT not set)"}");
        Console.WriteLine($"  Listen port  : {settings.ListenPort}");
        return 0;
    }
}
