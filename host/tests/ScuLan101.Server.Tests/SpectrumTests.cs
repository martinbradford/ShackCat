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
using YaesuAccScope;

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

    /// <summary>A frame as the radio sends it: each receiver with a tone, and an oscilloscope trace.</summary>
    private static SpectrumUpdate Frame(uint sequence, int mainTone = 1000, int subTone = 1500)
    {
        byte[] frame = new byte[4096];
        Array.Fill(frame, (byte)195, 0, 2 * Points);
        Array.Fill(frame, (byte)215, 1700, 1200);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(3068), 14_074_000);
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(3094), 7_100_000);
        frame[3062] = frame[3084] = (1 << 6) | 4;
        foreach ((int start, int tone, byte high) in ((int, int, byte)[])[(1700, mainTone, 180), (2300, subTone, 190)])
        {
            frame[start] = 1;
            frame[start + (tone / 20)] = 35;
            for (int column = 0; column < 200; column++)
            {
                frame[start + 200 + (2 * column)] = high;
                frame[start + 201 + (2 * column)] = (byte)(column / 2);
            }
        }

        // Time t4, oscilloscope attenuator 2, spectrum attenuator 1.
        frame[3056] = 4 | (2 << 3) | (1 << 5);
        return SpectrumLink.Update(AccFrame.Parse(frame), sequence);
    }

    [Fact]
    public void TheAudioInAFrameReachesTheViewer()
    {
        SpectrumUpdate update = Frame(7);

        Assert.True(AudioSpectrumRow.TryDecode(update.MainAudio, out AudioSpectrumRow? main));
        Assert.True(AudioSpectrumRow.TryDecode(update.SubAudio, out AudioSpectrumRow? sub));
        Assert.Equal((false, 7u, 1, 20, 200), (main.IsSub, main.Sequence, main.Attenuator, main.StepHz, main.Levels.Length));
        Assert.Equal((true, 7u, 1, 20, 200), (sub.IsSub, sub.Sequence, sub.Attenuator, sub.StepHz, sub.Levels.Length));
        Assert.Equal(1000, main.FrequencyOf(Array.IndexOf(main.Levels, (byte)220)));
        Assert.Equal(1500, sub.FrequencyOf(Array.IndexOf(sub.Levels, (byte)220)));
        Assert.Equal(50, main.PointOf(1000));

        Assert.True(OscilloscopeRow.TryDecode(update.MainOscilloscope, out OscilloscopeRow? trace));
        Assert.True(OscilloscopeRow.TryDecode(update.SubOscilloscope, out OscilloscopeRow? subTrace));
        Assert.Equal((false, 7u, 2, 4, 100, 200), (trace.IsSub, trace.Sequence, trace.Attenuator, trace.TimeSetting, trace.TimeMilliseconds, trace.Columns));
        Assert.Equal((180, 40), (trace.HighestOf(80), trace.LowestOf(80)));
        Assert.Equal((true, 190), (subTrace.IsSub, subTrace.HighestOf(80)));
    }

    [Fact]
    public void EachKindOfRowIsTakenOnlyForItself()
    {
        SpectrumUpdate update = Frame(1);
        byte[][] messages = [update.Main!, update.MainAudio!, update.MainOscilloscope!];
        for (int i = 0; i < messages.Length; i++)
        {
            byte[] message = messages[i];
            Assert.Equal(i == 0, SpectrumRow.TryDecode(message, out _));
            Assert.Equal(i == 1, AudioSpectrumRow.TryDecode(message, out _));
            Assert.Equal(i == 2, OscilloscopeRow.TryDecode(message, out _));
            foreach (int length in (int[])[0, 1, 15, message.Length - 1])
            {
                Assert.False(SpectrumRow.TryDecode(message.AsSpan(0, length), out _));
                Assert.False(AudioSpectrumRow.TryDecode(message.AsSpan(0, length), out _));
                Assert.False(OscilloscopeRow.TryDecode(message.AsSpan(0, length), out _));
            }
        }
    }

    [Fact]
    public void TheAudioPictureFollowsTheSignalsAndLeavesOutDc()
    {
        SpectrumPicture picture = SpectrumPicture.ForAudio(10);
        for (uint i = 0; i < 100; i++)
        {
            byte[] levels = new byte[200];
            Array.Fill(levels, (byte)180, 10, 140);
            Array.Fill(levels, (byte)230, 50, 8);
            levels[0] = levels[1] = 254;
            picture.Add(new AudioSpectrumRow { IsSub = false, Sequence = i, Attenuator = 0, StepHz = 20, Levels = levels });
        }

        Assert.Equal([0, 1000, 2000, 3000], picture.Marks(4));
        Assert.Equal(1, picture.HeightOf(230), 2);
        Assert.InRange(picture.HeightOf(180), 0.1, 0.25);
        Assert.Equal(0, picture.HeightOf(picture.Trace[0]));
        Assert.Equal(50, Array.IndexOf(picture.Pixels, picture.Pixels[52]));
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

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task AudioComesOnlyToAClientThatAsks(bool audio, bool oscilloscope)
    {
        await using WebApplication server = await StartServerAsync(0);
        SpectrumLink link = server.Services.GetRequiredService<SpectrumLink>();
        int rows = 0, audioRows = 0, traces = 0;
        await using SpectrumClient client = new(AddressOf(server), SpectrumReceivers.Both, 1, audio, oscilloscope);
        client.RowReceived += _ => Interlocked.Increment(ref rows);
        client.AudioReceived += _ => Interlocked.Increment(ref audioRows);
        client.OscilloscopeReceived += _ => Interlocked.Increment(ref traces);
        TaskCompletionSource ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
        client.StatusReceived += _ => ready.TrySetResult();
        client.Start();
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(5));
        for (uint i = 1; i <= 100; i++)
        {
            link.Send(Frame(i));
            await Task.Delay(10);
        }

        await WaitUntilAsync(() => Volatile.Read(ref rows) >= 200);
        await Task.Delay(200);
        Assert.Equal((200, audio ? 200 : 0, oscilloscope ? 200 : 0), (rows, audioRows, traces));
        Assert.Equal(0, client.RowsSkipped);
    }

    [Theory]
    [InlineData("")]
    [InlineData("?receiver=main&every=2&ack=1")]
    public async Task AViewerThatDoesntAskGetsExactlyWhatItAlwaysDid(string query)
    {
        await using WebApplication server = await StartServerAsync(0);
        SpectrumLink link = server.Services.GetRequiredService<SpectrumLink>();
        using ClientWebSocket viewer = new();
        await viewer.ConnectAsync(new Uri($"ws://{AddressOf(server)}/spectrum-data{query}"), CancellationToken.None);
        byte[] message = new byte[4096];
        _ = await viewer.ReceiveAsync(message, CancellationToken.None);
        List<byte[]> expected = [];
        for (uint i = 0; i < 10; i++)
        {
            SpectrumUpdate update = Frame(i);
            link.Send(update);
            await Task.Delay(10);
            if (query.Length == 0)
            {
                expected.AddRange([update.Main!, update.Sub!]);
            }
            else if (i % 2 == 0)
            {
                expected.Add(update.Main!);
            }
        }

        link.Send(new SpectrumUpdate(null, null, "{}"u8.ToArray()));
        List<byte[]> got = [];
        while (await viewer.ReceiveAsync(message, CancellationToken.None) is { MessageType: WebSocketMessageType.Binary } next)
        {
            got.Add(message[..next.Count]);
        }

        Assert.Equal(expected, got);
        Assert.All(got, row => Assert.Equal((882, 1), (row.Length, row[0])));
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
    [InlineData("?ack=1&audio=1&oscilloscope=1", 3 * SpectrumFlow.Window)]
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
            link.Send(Frame(i));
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
