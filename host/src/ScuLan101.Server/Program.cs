using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Threading.Channels;

namespace ScuLan101.Server;

/// <summary>
/// Serves a test page with the radio's live status and receive audio, and a Hamlib
/// rigctl connection for programs such as WSJT-X. Transmit is blocked. Still to come:
/// the SCU-LAN10 protocol, transmit audio, and spectrum frames from the Pico 2W.
/// </summary>
internal static class Program
{
    private static void Main(string[] args)
    {
        ServerSettings settings = ServerSettings.FromEnvironment();
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls($"http://0.0.0.0:{settings.WebPort}");
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<AudioCapture>();
        builder.Services.AddSingleton<CatLink>();
        builder.Services.AddHostedService(services => services.GetRequiredService<AudioCapture>());
        builder.Services.AddHostedService(services => services.GetRequiredService<CatLink>());
        builder.Services.AddHostedService<RigctlServer>();

        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/", () => Results.Content(TestPage.Html, "text/html; charset=utf-8"));
        app.MapGet("/status", (AudioCapture audio, CatLink cat) => Results.Json(new
        {
            radio = cat.Status,
            audio = new { running = audio.Running, blocks = audio.Blocks, overruns = audio.Overruns },
        }));
        app.Map("/audio", SendAudioAsync);
        app.Run();
    }

    private static async Task SendAudioAsync(HttpContext context, AudioCapture audio, IHostApplicationLifetime lifetime,
        ILoggerFactory loggers)
    {
        // Browsers let any web site open a WebSocket, so accept only our own page.
        string? origin = context.Request.Headers.Origin;
        bool foreignPage = origin is not null && origin != $"{context.Request.Scheme}://{context.Request.Host}";
        if (!context.WebSockets.IsWebSocketRequest || foreignPage)
        {
            context.Response.StatusCode = foreignPage ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest;
            return;
        }

        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, lifetime.ApplicationStopping);
        Guid id = Guid.NewGuid();
        ChannelReader<byte[]> blocks = audio.Subscribe(id);
        try
        {
            // Reading also notices a close. The Windows client sends text reports on its buffer.
            ILogger logger = loggers.CreateLogger("ScuLan101.Listener");
            Task closed = LogReportsUntilCloseAsync(socket, context.Connection.RemoteIpAddress, logger, stop);
            await foreach (byte[] block in blocks.ReadAllAsync(stop.Token))
            {
                await socket.SendAsync(block, WebSocketMessageType.Binary, true, stop.Token);
            }

            await closed;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The listener went away, or the server is stopping.
        }
        finally
        {
            audio.Unsubscribe(id);
        }
    }

    private static async Task LogReportsUntilCloseAsync(WebSocket socket, IPAddress? remote, ILogger logger,
        CancellationTokenSource stop)
    {
        byte[] message = new byte[1024];
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                WebSocketReceiveResult result = await socket.ReceiveAsync(message, stop.Token);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Text && result.EndOfMessage)
                {
                    // Keep to printable characters, so a client can't forge log lines.
                    string text = Encoding.ASCII.GetString(message, 0, result.Count);
                    logger.LogInformation("{Remote}: {Report}", remote,
                        string.Concat(text.Select(c => char.IsControl(c) ? ' ' : c)));
                }
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // Same outcome as a close.
        }

        await stop.CancelAsync();
    }
}
