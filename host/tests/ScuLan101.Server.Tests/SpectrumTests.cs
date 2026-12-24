using System.Buffers.Binary;
using System.Net;
using System.Net.WebSockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using ScuLan101.Spectrum;

namespace ScuLan101.Server.Tests;

/// <summary>The spectrum library: rows, the limit on what is on its way, the picture, and a real connection.</summary>
public sealed class SpectrumTests
{
    private const int Points = 850;

    private static SpectrumRow Row(uint sequence, long centre = 14_074_000, long carrier = 14_075_000, bool isSub = false)
    {
        byte[] levels = new byte[Points];
        Array.Fill(levels, (byte)60);
        SpectrumRow row = new()
        {
            IsSub = isSub,
            HasTuning = true,
            Placement = SpectrumPlacement.Center,
            Sequence = sequence,
            VfoHz = centre,
            CentreHz = centre,
            SpanHz = 20_000,
            PassbandHz = centre + 1500,
            SpanPoints = 791,
            CentrePoint = 425,
            Levels = levels,
        };
        levels[(int)Math.Round(row.PointOf(carrier))] = 200;
        return row;
    }

    [Fact]
    public void ARowSurvivesTheJourney()
    {
        SpectrumRow sent = Row(4_000_000_000, isSub: true);

        Assert.True(SpectrumRow.TryDecode(sent.Encode(), out SpectrumRow? got));

        Assert.Equal(sent.Levels, got.Levels);
        Assert.Equal(sent with { Levels = got.Levels }, got);
        Assert.Equal(14_074_000 - (425 * 20_000 / 791.0), got.FrequencyOf(0), 6);
        Assert.Equal(17, got.PointOf(got.FrequencyOf(17)), 6);
    }

    [Fact]
    public void DamagedRowsAreRefused()
    {
        byte[] good = Row(1).Encode();
        byte[] otherVersion = [.. good];
        otherVersion[0] = 2;

        Assert.False(SpectrumRow.TryDecode([], out _));
        Assert.False(SpectrumRow.TryDecode(good.AsSpan(0, 31), out _));
        Assert.False(SpectrumRow.TryDecode(good.AsSpan(0, good.Length - 1), out _));
        Assert.False(SpectrumRow.TryDecode(otherVersion, out _));
    }

    [Fact]
    public void LossesFromBeforeTheServerListenedAreLeftOut()
    {
        StartUpLosses losses = new();

        Assert.Equal(0, losses.LostSince(0, TimeSpan.FromSeconds(1)));
        Assert.Equal(0, losses.LostSince(624, TimeSpan.FromSeconds(5)));
        Assert.Equal(0, losses.LostSince(624, TimeSpan.FromSeconds(7)));
        Assert.Equal(3, losses.LostSince(627, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void OnlyAWindowOfRowsIsEverOnItsWay()
    {
        SpectrumFlow flow = new();
        int sent = 0;
        while (flow.TrySend(2))
        {
            sent += 2;
        }

        Assert.Equal(SpectrumFlow.Window, sent);
        flow.Acknowledge(4);
        Assert.True(flow.TrySend(2));
        Assert.True(flow.TrySend(2));
        Assert.False(flow.TrySend(1));
    }

    [Fact]
    public void ACarrierStaysInOneColumnWhenTheTuningMoves()
    {
        SpectrumPicture picture = new(10);
        for (uint i = 0; i < 5; i++)
        {
            picture.Add(Row(i));
        }

        picture.Add(Row(5, 14_076_000));

        int column = (int)Math.Round(picture.Latest!.PointOf(14_075_000));
        for (int line = 0; line < 6; line++)
        {
            int found = Array.IndexOf(picture.Pixels, picture.Pixels[column], line * Points, Points) - (line * Points);
            Assert.InRange(found, column - 1, column + 1);
        }

        // The rows that haven't come yet are the darkest colour.
        Assert.Single(picture.Pixels[(6 * Points)..].Distinct());
    }

    [Fact]
    public void ScrollingGivesTheSamePictureAsPaintingAfresh()
    {
        SpectrumPicture picture = new(8);
        for (uint i = 0; i < 20; i++)
        {
            picture.Add(Row(i, carrier: 14_070_000 + (i * 300)));
        }

        int[] scrolled = [.. picture.Pixels];
        picture.Range = picture.Range;

        Assert.Equal(scrolled, picture.Pixels);
    }

    [Fact]
    public void MarksAreRoundAndInsideTheRow()
    {
        SpectrumPicture picture = new();
        Assert.Empty(picture.Marks(8));
        picture.Add(Row(1));

        IReadOnlyList<long> marks = picture.Marks(8);

        Assert.InRange(marks.Count, 3, 12);
        Assert.All(marks, mark => Assert.Equal(0, mark % 1000));
        Assert.All(marks, mark => Assert.InRange(picture.Latest!.PointOf(mark), 0, Points - 1));
    }

    [Fact]
    public async Task TheClientReadsTheRealServersFeed()
    {
        await using WebApplication server = await StartServerAsync(0);
        string address = AddressOf(server);
        SpectrumLink link = server.Services.GetRequiredService<SpectrumLink>();
        List<SpectrumRow> rows = [];
        TaskCompletionSource<SpectrumStatus> status = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await using SpectrumClient client = new(address, SpectrumReceivers.Main, 2);
        client.StatusReceived += got => status.TrySetResult(got);
        client.RowReceived += row =>
        {
            lock (rows)
            {
                rows.Add(row);
            }
        };
        client.Start();
        Assert.False((await status.Task.WaitAsync(TimeSpan.FromSeconds(5))).PicoConnected);

        // Far more than the window, so it only works if the acknowledgements get through.
        for (uint i = 1; i <= 200; i++)
        {
            link.Send(new SpectrumUpdate(Row(i).Encode(), Row(i, isSub: true).Encode(), null));
            await Task.Delay(5);
        }

        await WaitUntilAsync(() => Count(rows) >= 100);
        Assert.Equal(100, Count(rows));
        Assert.All(rows, row => Assert.False(row.IsSub));
        Assert.Equal(0, client.RowsSkipped);
        Assert.True(client.IsConnected);
    }

    [Fact]
    public async Task TheClientConnectsAgainAfterTheServerRestarts()
    {
        WebApplication server = await StartServerAsync(0);
        string address = AddressOf(server);
        await using SpectrumClient client = new(address);
        client.Start();
        await WaitUntilAsync(() => client.IsConnected);
        await server.StopAsync();
        await server.DisposeAsync();
        await WaitUntilAsync(() => !client.IsConnected);

        await using WebApplication again = await StartServerAsync(new Uri($"http://{address}").Port);
        await WaitUntilAsync(() => client.IsConnected);
    }

    [Theory]
    [InlineData("?ack=1", SpectrumFlow.Window)]
    [InlineData("", 80)]
    public async Task AViewerThatAcknowledgesNothingGetsOneWindow(string query, int expected)
    {
        await using WebApplication server = await StartServerAsync(0);
        SpectrumLink link = server.Services.GetRequiredService<SpectrumLink>();
        using ClientWebSocket viewer = new();
        await viewer.ConnectAsync(new Uri($"ws://{AddressOf(server)}/spectrum-data{query}"), CancellationToken.None);
        byte[] message = new byte[4096];
        _ = await viewer.ReceiveAsync(message, CancellationToken.None);
        for (uint i = 1; i <= 40; i++)
        {
            link.Send(new SpectrumUpdate(Row(i).Encode(), Row(i, isSub: true).Encode(), null));
            await Task.Delay(5);
        }

        // Then a status, which is never held back, marks the end.
        link.Send(new SpectrumUpdate(null, null, "{}"u8.ToArray()));
        int rows = 0;
        while ((await viewer.ReceiveAsync(message, CancellationToken.None)).MessageType == WebSocketMessageType.Binary)
        {
            rows++;
        }

        Assert.Equal(expected, rows);
        if (query.Length == 0)
        {
            return;
        }

        // Room again, and what comes is new.
        byte[] count = new byte[sizeof(uint)];
        BinaryPrimitives.WriteInt32LittleEndian(count, rows);
        await viewer.SendAsync(count, WebSocketMessageType.Binary, true, CancellationToken.None);
        await Task.Delay(200);
        link.Send(new SpectrumUpdate(Row(41).Encode(), null, null));
        WebSocketReceiveResult next = await viewer.ReceiveAsync(message, CancellationToken.None);
        Assert.True(SpectrumRow.TryDecode(message.AsSpan(0, next.Count), out SpectrumRow? row));
        Assert.Equal(41u, row.Sequence);
    }

    private static int Count(List<SpectrumRow> rows)
    {
        lock (rows)
        {
            return rows.Count;
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using CancellationTokenSource limit = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(20, limit.Token);
        }
    }

    private static string AddressOf(WebApplication server)
    {
        return new Uri(server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()).Authority;
    }

    /// <summary>The server's own spectrum page and feed, without the rest of it or any hardware.</summary>
    private static async Task<WebApplication> StartServerAsync(int port)
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseKestrel(options => options.Listen(IPAddress.Loopback, port));
        builder.Logging.ClearProviders();
        builder.Services.AddSingleton(new ServerSettings());
        builder.Services.AddSingleton<ClientList>();
        builder.Services.AddSingleton<SpectrumLink>();
        WebApplication server = builder.Build();
        server.UseWebSockets();
        SpectrumPage.Map(server);
        await server.StartAsync();
        return server;
    }
}
