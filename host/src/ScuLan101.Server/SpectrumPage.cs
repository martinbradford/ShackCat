using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Threading.Channels;
using ScuLan101.Spectrum;

namespace ScuLan101.Server;

/// <summary>
/// The live spectrum page, and the WebSocket it reads: binary messages are rows
/// (<see cref="SpectrumRow"/>), text messages are the state of the link, as JSON.
/// </summary>
internal static class SpectrumPage
{
    private const int MaximumSkip = 25;
    private static readonly string _html = Dashboard.ReadPage("Spectrum.html");

    public static void Map(WebApplication app)
    {
        app.MapGet("/spectrum", (HttpContext context) => Dashboard.ShowPage(context, _html));
        app.Map("/spectrum-data", SendAsync);
    }

    /// <summary>
    /// Query: <c>receiver</c> is main, sub or both (the default), and <c>every</c> is 1 for all
    /// 25 rows a second, 2 for every other one and so on. With <c>ack=1</c> the viewer says how many
    /// rows have reached it, and only a few are ever on their way (<see cref="SpectrumFlow"/>).
    /// </summary>
    private static async Task SendAsync(HttpContext context, SpectrumLink spectrum, ClientList clients,
        IHostApplicationLifetime lifetime, ILoggerFactory loggers)
    {
        if (!Program.IsAcceptable(context))
        {
            return;
        }

        using ClientList.Connection? connection = clients.Open(context.Connection.RemoteIpAddress,
            ClientList.Connection.Spectrum, lifetime.ApplicationStopping);
        if (connection is null)
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        string receiver = context.Request.Query["receiver"].ToString();
        int every = int.TryParse(context.Request.Query["every"], out int asked) ? Math.Clamp(asked, 1, MaximumSkip) : 1;
        SpectrumFlow? flow = context.Request.Query["ack"] == "1" ? new SpectrumFlow() : null;
        using WebSocket socket = await context.WebSockets.AcceptWebSocketAsync();
        using CancellationTokenSource stop = CancellationTokenSource.CreateLinkedTokenSource(
            context.RequestAborted, connection.Stopping);
        ChannelReader<SpectrumUpdate> updates = spectrum.Subscribe(connection.Id);
        try
        {
            Task closed = Program.LogReportsUntilCloseAsync(socket, context.Connection.RemoteIpAddress,
                loggers.CreateLogger("ScuLan101.Spectrum"), stop, message =>
                {
                    if (message.Length == sizeof(uint))
                    {
                        flow?.Acknowledge(BinaryPrimitives.ReadUInt32LittleEndian(message.Span));
                    }
                });
            int count = 0;
            await foreach (SpectrumUpdate update in updates.ReadAllAsync(stop.Token))
            {
                if (update.Status is not null)
                {
                    await socket.SendAsync(update.Status, WebSocketMessageType.Text, true, stop.Token);
                    continue;
                }

                if (count++ % every != 0)
                {
                    continue;
                }

                byte[]? main = receiver != "sub" ? update.Main : null;
                byte[]? sub = receiver != "main" ? update.Sub : null;
                if (flow?.TrySend((main is null ? 0 : 1) + (sub is null ? 0 : 1)) == false)
                {
                    // The network is behind. A newer frame will do when there's room.
                    continue;
                }

                if (main is not null)
                {
                    await socket.SendAsync(main, WebSocketMessageType.Binary, true, stop.Token);
                }

                if (sub is not null)
                {
                    await socket.SendAsync(sub, WebSocketMessageType.Binary, true, stop.Token);
                }
            }

            await closed;
        }
        catch (Exception ex) when (ex is OperationCanceledException or WebSocketException)
        {
            // The viewer went away, or the server is stopping.
        }
        finally
        {
            spectrum.Unsubscribe(connection.Id);
        }
    }
}
