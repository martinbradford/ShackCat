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
        Console.WriteLine($"SCU-LAN101 server {version}: not yet implemented.");
        return 0;
    }
}
