using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using ScuLan101.Protocol;

namespace ScuLan101.Server;

/// <summary>
/// Serves a test page with the radio's live status and receive audio, and a Hamlib
/// rigctl connection for programs such as WSJT-X. Transmit is locked off by default; see
/// <see cref="TransmitControl"/>. Still to come: the SCU-LAN10 protocol, raw CAT over the
/// network, and spectrum frames from the Pico 2W.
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

        // Services stop in reverse order, so TransmitControl unkeys while CatLink still works.
        builder.Services.AddSingleton<TransmitControl>();
        builder.Services.AddSingleton<TransmitAudio>();
        builder.Services.AddHostedService(services => services.GetRequiredService<TransmitControl>());
        builder.Services.AddHostedService(services => services.GetRequiredService<TransmitAudio>());
        builder.Services.AddHostedService<RigctlServer>();

        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.MapGet("/", () => Results.Content(TestPage.Html, "text/html; charset=utf-8"));
        app.MapGet("/status", (AudioCapture audio, CatLink cat, TransmitControl transmit, TransmitAudio transmitAudio) => Results.Json(new
        {
            radio = cat.Status,
            audio = new { running = audio.Running, blocks = audio.Blocks, overruns = audio.Overruns },
            transmit = transmit.Describe(),
            transmitAudio = transmitAudio.Describe(),
        }));

        // Stopping is always allowed, from anywhere on the network.
        app.MapPost("/transmit/stop", (TransmitControl transmit) =>
        {
            transmit.StopByHand();
            return Results.Ok();
        });
        app.MapPost("/power/on", (HttpContext context, CatLink cat, ILoggerFactory loggers) =>
            ChangePower(context, "on", cat.TrySwitchOn, loggers));
        app.MapPost("/power/off", (HttpContext context, TransmitControl transmit, ILoggerFactory loggers) =>
            ChangePower(context, "off", transmit.TrySwitchRadioOff, loggers));
        app.Map("/transmit-audio", ReceiveTransmitAudioAsync);
        app.Map("/audio", SendAudioAsync);
        app.Run();
    }

    private static async Task SendAudioAsync(HttpContext context, AudioCapture audio, IHostApplicationLifetime lifetime,
        ILoggerFactory loggers)
    {
        if (!IsAcceptable(context))
        {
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

    private static IResult ChangePower(HttpContext context, string wanted, Func<string?> change, ILoggerFactory loggers)
    {
        if (IsForeignPage(context))
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        string? problem = change();
        loggers.CreateLogger("ScuLan101.Power").LogInformation("Radio power {Wanted} for {Remote}: {Outcome}",
            wanted, context.Connection.RemoteIpAddress, problem ?? "done");
        return problem is null ? Results.Ok() : Results.Text(problem, statusCode: StatusCodes.Status409Conflict);
    }

    /// <summary>Browsers let any web site send requests here, so accept only our own page.</summary>
    private static bool IsForeignPage(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin;
        return origin is not null && origin != $"{context.Request.Scheme}://{context.Request.Host}";
    }

    private static bool IsAcceptable(HttpContext context)
    {
        bool foreignPage = IsForeignPage(context);
        if (context.WebSockets.IsWebSocketRequest && !foreignPage)
        {
            return true;
        }

        context.Response.StatusCode = foreignPage ? StatusCodes.Status403Forbidden : StatusCodes.Status400BadRequest;
        return false;
    }

    private static async Task ReceiveTransmitAudioAsync(HttpContext context, TransmitAudio audio, TransmitControl control,
        IHostApplicationLifetime lifetime)
    {
        if (!IsAcceptable(context))
        {
            return;
        }

        Guid id = Guid.NewGuid();
        int bufferMs = int.TryParse(context.Request.Query["bufferMs"], out int asked) ? Math.Clamp(asked, 20, 500) : 100;
        bool automatic = bool.TryParse(context.Request.Query["automatic"], out bool wanted) && wanted;
        if (audio.Connect(id, bufferMs, automatic) is not JitterBuffer buffer)
        {
            // Locked, or another computer is already connected.
            context.Response.StatusCode = control.Enabled ? StatusCodes.Status409Conflict : StatusCodes.Status423Locked;
            return;
        }

        try
        {
            using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted, lifetime.ApplicationStopping);
            control.AudioStarted(context.Connection.RemoteIpAddress);
            byte[] block = new byte[8192];
            while (true)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(block.AsMemory(), stop.Token);
                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    break;
                }

                // A block is a sequence number and whole stereo frames, in one piece.
                if (!result.EndOfMessage || result.Count <= sizeof(uint) || result.Count % 4 != 0)
                {
                    break;
                }

                buffer.Write(BinaryPrimitives.ReadUInt32LittleEndian(block),
                    MemoryMarshal.Cast<byte, short>(block.AsSpan(sizeof(uint), result.Count - sizeof(uint))));
                control.AudioArrived();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The client went away, or the server is stopping.
        }
        finally
        {
            control.AudioEnded();
            audio.Disconnect(id);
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
