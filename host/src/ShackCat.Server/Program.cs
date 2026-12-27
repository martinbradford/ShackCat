using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Channels;
using ShackCat.Protocol;

namespace ShackCat.Server;

/// <summary>
/// Serves the dashboard, the radio's spectrum from the Pico 2W, the radio's audio to and from the Windows client, and a Hamlib
/// rigctl connection for programs such as WSJT-X. Transmit is locked off by default; see
/// <see cref="TransmitControl"/>. Raw Yaesu CAT has its own port. Still to come: the SCU-LAN10
/// protocol.
/// </summary>
internal static class Program
{
    private static readonly TimeSpan _listenerSilenceLimit = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _senderSilenceLimit = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _reportInterval = TimeSpan.FromMinutes(1);

    // Requests that use the CAT port each hold a thread while the radio answers. By default only
    // one per processor is ready, and more come slowly, which held up the audio meanwhile.
    private const int ReadyThreads = 100;

    private static void Main(string[] args)
    {
        ThreadPool.GetMinThreads(out _, out int completionThreads);
        ThreadPool.SetMinThreads(ReadyThreads, completionThreads);
        ServerSettings settings = ServerSettings.FromEnvironment();
        WebApplicationBuilder builder = WebApplication.CreateBuilder(args);
        builder.WebHost.UseUrls($"http://0.0.0.0:{settings.WebPort}");
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton<ClientList>();
        builder.Services.AddSingleton<Accounts>();
        builder.Services.AddSingleton<PiStatus>();
        builder.Services.AddHostedService(services => services.GetRequiredService<PiStatus>());
        builder.Services.AddSingleton<AudioCapture>();
        builder.Services.AddSingleton<CatLink>();
        builder.Services.AddHostedService(services => services.GetRequiredService<AudioCapture>());
        builder.Services.AddHostedService(services => services.GetRequiredService<CatLink>());

        // Services stop in reverse order, so TransmitControl unkeys while CatLink still works.
        builder.Services.AddSingleton<TransmitControl>();
        builder.Services.AddSingleton<TransmitAudio>();
        builder.Services.AddHostedService(services => services.GetRequiredService<TransmitControl>());
        builder.Services.AddHostedService(services => services.GetRequiredService<TransmitAudio>());
        builder.Services.AddSingleton<IRadioPower, RadioPower>();
        // Disposed with the other singletons when the server stops.
        TapoPowerSocket? psuSocket = settings.PsuConfigured
            ? new TapoPowerSocket(settings.TapoUser!, settings.TapoPassword!, settings.TapoHost!, settings.TapoSocket!)
            : null;
        if (psuSocket is not null)
        {
            builder.Services.AddSingleton(psuSocket);
        }

        builder.Services.AddSingleton(services => new PsuPowerService(psuSocket,
            settings.TapoSocket, services.GetRequiredService<IRadioPower>(), PsuTimings.Normal, TimeProvider.System,
            services.GetRequiredService<ILogger<PsuPowerService>>()));
        builder.Services.AddHostedService(services => services.GetRequiredService<PsuPowerService>());
        builder.Services.AddHostedService<RigctlServer>();
        builder.Services.AddHostedService<RawCatServer>();
        builder.Services.AddSingleton<UdpAudio>();
        builder.Services.AddHostedService(services => services.GetRequiredService<UdpAudio>());

        builder.Services.AddSingleton<SpectrumLink>();
        builder.Services.AddHostedService(services => services.GetRequiredService<SpectrumLink>());

        WebApplication app = builder.Build();
        app.UseWebSockets();
        app.Services.GetRequiredService<SpectrumLink>().RadioHeard = app.Services.GetRequiredService<CatLink>().RadioHeard;
        _ = app.Services.GetRequiredService<Accounts>();
        Dashboard.Map(app);
        SpectrumPage.Map(app);
        app.MapGet("/status", (AudioCapture audio, CatLink cat, TransmitControl transmit, TransmitAudio transmitAudio,
            SpectrumLink spectrum) => Results.Json(new
        {
            radio = cat.Status,
            cat = cat.DescribeTraffic(),
            audio = new { running = audio.Running, blocks = audio.Blocks, overruns = audio.Overruns },
            transmit = transmit.Describe(),
            transmitAudio = transmitAudio.Describe(),
            spectrum = spectrum.Now,
        }));

        // Stopping is always allowed, from anywhere on the network.
        app.MapPost("/transmit/stop", (TransmitControl transmit) =>
        {
            transmit.StopByHand();
            return Results.Ok();
        });
        app.MapPost("/power/on", (HttpContext context, CatLink cat, ClientList clients, ILoggerFactory loggers) =>
            ChangePower(context, "on", cat.TrySwitchOn, clients, loggers));
        app.MapPost("/power/off", (HttpContext context, TransmitControl transmit, ClientList clients, ILoggerFactory loggers) =>
            ChangePower(context, "off", transmit.TrySwitchRadioOff, clients, loggers));
        app.Map("/transmit-audio", ReceiveTransmitAudioAsync);
        app.Map("/audio", SendAudioAsync);
        app.Run();
    }

    private static async Task SendAudioAsync(HttpContext context, AudioCapture audio, UdpAudio udp, ClientList clients,
        IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!IsAcceptable(context))
        {
            return;
        }

        using ClientList.Connection? connection = clients.Open(context.Connection.RemoteIpAddress,
            ClientList.Connection.Listening, lifetime.ApplicationStopping);
        if (connection is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        using UdpAudio.Link? link = WantsUdp(context) ? udp.Open(ClientAddress(context), null) : null;
        if (WantsUdp(context) && link is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }

        (AudioFormat format, PacketChannels channels) = ReadFormat(context);
        using WebSocket socket = await AcceptAsync(context);
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, connection.Stopping);
        Guid id = connection.Id;
        ChannelReader<byte[]> blocks = audio.Subscribe(id);
        try
        {
            // Reading also notices a close. The Windows client sends text reports on its buffer.
            ILogger logger = loggers.CreateLogger("ShackCat.Listener");
            Task closed = LogReportsUntilCloseAsync(socket, context.Connection.RemoteIpAddress, logger, stop);
            if (link is not null)
            {
                await SendTextAsync(socket, link.Offer, stop.Token);
                await SendPacketsAsync(link, blocks, format, channels, stop.Token);
                logger.LogInformation("{Remote}: UDP audio ended, nothing heard from the client", link.Client);
                await stop.CancelAsync();
                await closed;
                return;
            }

            AudioEncoder encoder = new(format, channels);
            byte[] encoded = new byte[sizeof(uint) + format.BlockBytes(encoder.ChannelCount)];
            await foreach (byte[] block in blocks.ReadAllAsync(stop.Token))
            {
                block.AsSpan(0, sizeof(uint)).CopyTo(encoded);
                encoder.Encode(block.AsSpan(sizeof(uint))).CopyTo(encoded.AsSpan(sizeof(uint)));
                await socket.SendAsync(encoded, WebSocketMessageType.Binary, true, stop.Token);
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

    /// <summary>Sends the radio's audio as packets until the client has been silent for too long.</summary>
    private static async Task SendPacketsAsync(UdpAudio.Link link, ChannelReader<byte[]> blocks, AudioFormat format,
        PacketChannels channels, CancellationToken stop)
    {
        PacketBuilder builder = new(link.Token, format, channels);
        byte[] packet = new byte[AudioPacket.MaximumBytes];
        await foreach (byte[] block in blocks.ReadAllAsync(stop))
        {
            if (link.Silence > _listenerSilenceLimit)
            {
                return;
            }

            builder.RepeatMs = link.RepeatMs;
            for (int part = 0; part < builder.PacketsPerBlock; part++)
            {
                int length = builder.Build(BinaryPrimitives.ReadUInt32LittleEndian(block), part, UdpAudio.Microseconds,
                    block.AsSpan(sizeof(uint)), packet);
                await link.SendAsync(packet.AsMemory(0, length), stop);
            }
        }
    }

    /// <summary>
    /// The format a client asked for. Over TCP, a client that doesn't know about formats always
    /// gets and sends full stereo. Over UDP, each packet says what it holds.
    /// </summary>
    private static (AudioFormat Format, PacketChannels Channels) ReadFormat(HttpContext context)
    {
        bool knowsFormats = KnowsFormats(context);
        AudioFormat format = knowsFormats && Enum.TryParse(context.Request.Query["format"], true, out AudioFormat asked)
            && Enum.IsDefined(asked) ? asked : AudioFormat.Full;
        PacketChannels channels = (knowsFormats || WantsUdp(context))
            && Enum.TryParse(context.Request.Query["channels"], true, out PacketChannels wanted)
            && Enum.IsDefined(wanted) ? wanted : PacketChannels.Both;
        return (format, channels);
    }

    private static bool KnowsFormats(HttpContext context)
    {
        return NewestProtocol(context) is not null;
    }

    private static string? NewestProtocol(HttpContext context)
    {
        IList<string> offered = context.WebSockets.WebSocketRequestedProtocols;
        return offered.Contains(AudioFormats.SilenceSubProtocol) ? AudioFormats.SilenceSubProtocol
            : offered.Contains(AudioFormats.SubProtocol) ? AudioFormats.SubProtocol
            : null;
    }

    private static Task<WebSocket> AcceptAsync(HttpContext context)
    {
        return context.WebSockets.AcceptWebSocketAsync(NewestProtocol(context));
    }

    private static bool WantsUdp(HttpContext context)
    {
        return context.Request.Query["link"] == "udp";
    }

    private static IPAddress? ClientAddress(HttpContext context)
    {
        IPAddress? address = context.Connection.RemoteIpAddress;
        return address is { IsIPv4MappedToIPv6: true } ? address.MapToIPv4() : address;
    }

    private static Task SendTextAsync(WebSocket socket, string text, CancellationToken stop)
    {
        return socket.SendAsync(Encoding.ASCII.GetBytes(text), WebSocketMessageType.Text, true, stop);
    }

    private static IResult ChangePower(HttpContext context, string wanted, Func<string?> change, ClientList clients,
        ILoggerFactory loggers)
    {
        if (IsForeignPage(context) || clients.LevelOf(context.Connection.RemoteIpAddress) != AccessLevel.Full)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }

        string? problem = change();
        loggers.CreateLogger("ShackCat.Power").LogInformation("Radio power {Wanted} for {Remote}: {Outcome}",
            wanted, context.Connection.RemoteIpAddress, problem ?? "done");
        return problem is null ? Results.Ok() : Results.Text(problem, statusCode: StatusCodes.Status409Conflict);
    }

    /// <summary>Browsers let any web site send requests here, so accept only our own page.</summary>
    internal static bool IsForeignPage(HttpContext context)
    {
        string? origin = context.Request.Headers.Origin;
        return origin is not null && origin != $"{context.Request.Scheme}://{context.Request.Host}";
    }

    internal static bool IsAcceptable(HttpContext context)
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
        UdpAudio udp, ClientList clients, IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!IsAcceptable(context))
        {
            return;
        }

        if (clients.LevelOf(context.Connection.RemoteIpAddress) != AccessLevel.Full)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        Guid id = Guid.NewGuid();
        (AudioFormat format, PacketChannels sent) = ReadFormat(context);
        int channels = sent == PacketChannels.Both ? 2 : 1;
        int bufferMs = int.TryParse(context.Request.Query["bufferMs"], out int asked) ? Math.Clamp(asked, 20, 500) : 100;
        bool automatic = bool.TryParse(context.Request.Query["automatic"], out bool wanted) && wanted;
        if (audio.Connect(id, bufferMs, automatic, format) is not JitterBuffer buffer)
        {
            // Locked, or another computer is already connected.
            context.Response.StatusCode = control.Enabled ? StatusCodes.Status409Conflict : StatusCodes.Status423Locked;
            return;
        }

        try
        {
            using ClientList.Connection? connection = clients.Open(context.Connection.RemoteIpAddress,
                ClientList.Connection.TransmitAudio, lifetime.ApplicationStopping);
            if (connection is null)
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }

            using WebSocket socket = await AcceptAsync(context);
            using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted, connection.Stopping);
            control.AudioStarted(context.Connection.RemoteIpAddress);
            if (WantsUdp(context))
            {
                await ReceivePacketsAsync(socket, udp, ClientAddress(context), buffer, audio, control,
                    loggers.CreateLogger("ShackCat.Sender"), stop);
                return;
            }

            byte[] block = new byte[8192];
            short[] stereo = new short[block.Length];
            int expected = sizeof(uint) + format.BlockBytes(channels);
            bool knowsSilence = NewestProtocol(context) == AudioFormats.SilenceSubProtocol;
            short[] silence = new short[format.BlockBytes(2) / sizeof(short)];
            while (true)
            {
                ValueWebSocketReceiveResult result = await socket.ReceiveAsync(block.AsMemory(), stop.Token);
                if (result.MessageType != WebSocketMessageType.Binary)
                {
                    break;
                }

                // Or the number of silent blocks in a row, instead of the audio.
                if (knowsSilence && result.EndOfMessage && result.Count == sizeof(uint) + 1
                    && block[sizeof(uint)] is > 0 and <= AudioPacket.MaximumSilentBlocks)
                {
                    for (uint i = 0; i < block[sizeof(uint)]; i++)
                    {
                        buffer.Write(unchecked(BinaryPrimitives.ReadUInt32LittleEndian(block) + i), silence);
                    }

                    control.AudioArrived();
                    continue;
                }

                // A block is a sequence number and 5 ms of audio, in one piece.
                if (!result.EndOfMessage || result.Count != expected)
                {
                    break;
                }

                buffer.Write(BinaryPrimitives.ReadUInt32LittleEndian(block),
                    AudioFormats.AsStereo(block.AsSpan(sizeof(uint), result.Count - sizeof(uint)), channels, stereo));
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

    /// <summary>
    /// Takes transmit audio packets until the client's TCP connection closes or its packets stop.
    /// The caller then ends any transmission, as it does for the original link.
    /// </summary>
    private static async Task ReceivePacketsAsync(WebSocket socket, UdpAudio udp, IPAddress? client, JitterBuffer buffer,
        TransmitAudio audio, TransmitControl control, ILogger logger, CancellationTokenSource stop)
    {
        PacketReceiver receiver = new(buffer);
        using UdpAudio.Link? link = udp.Open(client, (packet, now) =>
        {
            if (receiver.Add(packet, now))
            {
                control.AudioArrived();
            }
        });
        if (link is null)
        {
            return;
        }

        audio.Packets = receiver.GetStats;
        try
        {
            await SendTextAsync(socket, link.Offer, stop.Token);
            Task closed = LogReportsUntilCloseAsync(socket, client, logger, stop);
            long reportedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            while (!closed.IsCompleted && link.Silence < _senderSilenceLimit)
            {
                await Task.WhenAny(closed, Task.Delay(500, CancellationToken.None));
                if (System.Diagnostics.Stopwatch.GetElapsedTime(reportedAt) > _reportInterval)
                {
                    reportedAt = System.Diagnostics.Stopwatch.GetTimestamp();
                    LogTransmitLink(logger, link.Client, receiver, buffer);
                }
            }

            LogTransmitLink(logger, link.Client, receiver, buffer);
            logger.LogInformation("{Remote}: transmit audio over UDP ended, {Reason}", link.Client,
                closed.IsCompleted ? "connection closed" : "packets stopped");
            await stop.CancelAsync();
            await closed;
        }
        finally
        {
            audio.Packets = null;
        }
    }

    private static void LogTransmitLink(ILogger logger, IPAddress client, PacketReceiver receiver, JitterBuffer buffer)
    {
        BufferStats stats = buffer.GetStats();
        logger.LogInformation("{Remote}: transmit audio over UDP, {Format}, buffer {Target} ms, gaps {Gaps}, blocks lost {Lost}, {Packets}",
            client, buffer.Format, buffer.TargetMs, stats.Gaps, stats.BlocksLost, receiver.GetStats());
    }

    internal static async Task LogReportsUntilCloseAsync(WebSocket socket, IPAddress? remote, ILogger logger,
        CancellationTokenSource stop, Action<ReadOnlyMemory<byte>>? onBinary = null)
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

                if (result.MessageType == WebSocketMessageType.Binary && result.EndOfMessage)
                {
                    onBinary?.Invoke(message.AsMemory(0, result.Count));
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
