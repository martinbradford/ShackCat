# Spectrum

The Pico 2W passes the radio's own scope frames to the Pi over USB ([pico-capture-design.md](pico-capture-design.md)). The server decodes them with Colin MM5AGM's `YaesuAccScope` library and sends them to whoever is viewing.

## Seeing it

Open `http://<Pi address>:8080/spectrum` in a browser, or follow the link on the dashboard. It's a test page: it shows what the radio sends and doesn't control anything.

- Main, Sub or both, each with a trace and a waterfall. The red line is the VFO. Point at a signal to read its frequency.
- **Automatic level** follows the noise floor. Without it, **Floor** sets the level at the bottom. **Range** sets how much is shown above it.
- **Smooth the trace** averages about the last four rows. The waterfall always shows the rows as they came.
- The horizontal lines are about 10 dB apart. The radio sends no absolute level, so they have no numbers.
- When you tune, older rows move so that a signal stays in one column.

The Windows client has the same picture in a window of its own: press **Spectrum**. It works whether or not the audio is running, and its choices are part of the client's profiles, so a profile for a slow link can ask for fewer rows. The window says how much of the network the spectrum is using.

Tick **Audio** to add each receiver's audio spectrum and its waterfall, from 0 to 4 kHz. It starts off, because it takes about a quarter more of the network. The radio works it out before the volume control but after the receive filter, so it shows the filter's shape and the signals inside it. It looks best with the radio's AGC on. Its colours follow the strongest signals, and **Floor** and **Range** don't change them.

### Tuning with the mouse

In the Windows client's **Spectrum** window, on the receiver under the pointer, Main or Sub:

| Mouse | Tunes |
|---|---|
| Click in the trace or the waterfall | To exactly that frequency, with no rounding |
| Wheel | 100 Hz a notch, up or down from the present frequency |
| Shift and wheel | 1 kHz a notch |
| Ctrl and wheel | 10 kHz a notch |

- A click that only brings the window to the front doesn't tune. The next one does. The wheel works even when another program is in front.
- Nothing is tuned while the radio transmits, nor made up for afterwards. The window says why a frequency wasn't set.
- The red line and the frequencies always come from the radio, so they follow WSJT-X, 101Cats or the radio's own dial.
- The client sends one frequency at a time and waits for the radio to confirm it (`RadioTuner.cs`). With a fast wheel it leaves out those in between, so it can't fill the radio's CAT port. It uses the Pi's raw CAT port, `SHACKCAT_RAW_CAT_PORT` ([cat.md](cat.md)).

### Band and mode

Above each receiver's spectrum are its **band** and **mode**. They show what the radio is on, whoever changed it, within about a second. They work even when no spectrum arrives, and are empty when the radio doesn't answer.

- Choosing a band goes to the frequency and mode where that receiver last was on it. Main and Sub have a memory each. The first time, it starts at a usual SSB frequency (CW on 30 m, AM on **MW** and **General**).
- The memory also learns from tuning done in other programs or on the radio, while the **Spectrum** window is open and shows that receiver. A frequency and mode count once they have stayed the same for half a second.
- **General** is everything outside the other bands. The bands have their widest edges in any country, so check your own before transmitting.
- As with tuning, nothing changes while the radio transmits.

The memory is in `band-memory.json`, beside the client's [profiles](client-profiles.md), so each computer has its own. To forget everything, close the window and delete the file.

The client sets the frequency and mode itself, and doesn't use the radio's band command. The reason is in [cat.md](cat.md#findings).

The server reads the port in `SHACKCAT_PICO_PORT`. Use the name under `/dev/serial/by-id/`, because `/dev/ttyACM0` can change when the Pico is plugged in again. The Pico can be unplugged and plugged in at any time.

If the Pico is on the GPIO header instead, set `SHACKCAT_PICO_LINK=serial` and give the header's port, e.g. `/dev/ttyAMA3` ([pico-board-wiring.md](pico-board-wiring.md)).

When nothing arrives, the page and the dashboard say why:

| Message | Meaning |
|---|---|
| the Pico isn't connected | Unplugged, or the port's name is wrong |
| nothing heard from the radio | No heartbeat on ACC pin 12: the radio is off, or that wire is open |
| the radio is on but isn't sending its spectrum | The heartbeat arrives but no frames do: check ACC pins 4, 5, 6 and 11 |

## For programs

This is our own format, not the SCU-LAN10's, which is still to be documented ([scu-lan10-protocol.md](scu-lan10-protocol.md)). A C# program should use the library below. Any other can read the feed directly.

### The C# library

The library contains no code by Colin MM5AGM, but it exists only because he worked out the radio's scope data and shared it in [Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum). Please credit him in programs that use it.

`host/src/ShackCat.Spectrum` is a library for .NET 8 or later. It uses no packages, no user interface and nothing that only Windows has. It is under the BSD 3-Clause licence, unlike the rest of this repository, so a program under another licence can include it. To keep it so, never put GPL code in it or make it refer to our other projects.

| Class | What it does |
|---|---|
| `SpectrumClient` | Connects to the Pi, connects again after a break, and raises `RowReceived` and `StatusReceived`. The events come on a background thread |
| `SpectrumRow` | One row of one receiver: the levels, VFO, centre and span, with `FrequencyOf` and `PointOf` to go between points and hertz |
| `SpectrumPicture` | Makes the waterfall's pixels and the averaged trace from the rows, moves old rows when the tuning changes, and follows the noise floor. `Marks` gives round frequencies for an axis |
| `AudioSpectrumRow` | One receiver's audio spectrum: 200 levels, 20 Hz apart. `SpectrumPicture.ForAudio()` makes its waterfall |
| `OscilloscopeRow` | One receiver's oscilloscope trace: the highest and lowest sample in each of 200 columns, and the radio's settings |
| `SpectrumFlow` | The limit on rows waiting on the network. Only the server needs it |

Refer to the project, or build it and refer to `ShackCat.Spectrum.dll`. `ShackCat.Client` is an example with Windows Forms (`SpectrumForm.cs`, `SpectrumView.cs`).

This is a complete waterfall for Avalonia, tried with .NET 10 and Avalonia 12.1.6:

```csharp
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using ShackCat.Spectrum;

/// <summary>Shows one receiver's waterfall while it is on the screen.</summary>
public sealed class SpectrumWaterfall : Control
{
    private readonly SpectrumPicture _picture = new();
    private SpectrumClient? _client;
    private WriteableBitmap? _bitmap;

    public string Server { get; init; } = "";

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _client = new SpectrumClient(Server, SpectrumReceivers.Main);
        _client.RowReceived += row => Dispatcher.UIThread.Post(() => Show(row));
        _client.Start();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _ = _client?.DisposeAsync().AsTask();
        _client = null;
    }

    private void Show(SpectrumRow row)
    {
        _picture.Add(row);
        if (_bitmap is null || _bitmap.PixelSize.Width != _picture.Width)
        {
            _bitmap = new WriteableBitmap(new PixelSize(_picture.Width, _picture.Rows), new Vector(96, 96),
                PixelFormat.Bgra8888, AlphaFormat.Opaque);
        }

        using (ILockedFramebuffer frame = _bitmap.Lock())
        {
            for (int y = 0; y < _picture.Rows; y++)
            {
                Marshal.Copy(_picture.Pixels, y * _picture.Width, frame.Address + (y * frame.RowBytes), _picture.Width);
            }
        }

        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        if (_bitmap is not null)
        {
            context.DrawImage(_bitmap, new Rect(Bounds.Size));
        }
    }
}
```

For the trace, draw `picture.Trace` with `picture.HeightOf(level)`, which is 0 at the bottom and 1 at the top. A row's 850 points go a little beyond its span at each end.

For the audio, ask for it when making the client. An audio picture is drawn in the same way, with frequencies from 0 Hz:

```csharp
SpectrumPicture audio = SpectrumPicture.ForAudio();
SpectrumClient client = new(server, SpectrumReceivers.Main, audio: true, oscilloscope: true);
client.AudioReceived += row => Dispatcher.UIThread.Post(() => audio.Add(row));
client.OscilloscopeReceived += trace => { /* trace.HighestOf(column), trace.LowestOf(column) */ };
```

### The feed

Open a WebSocket to `ws://<Pi address>:8080/spectrum-data`. Query:

- `receiver`: `main`, `sub` or `both` (the default).
- `every`: `1` for all 25 rows a second (the default), `2` for every other one, up to `25`.
- `ack`: `1` if the viewer will say how many rows have reached it. Use this on anything but a local network.
- `audio`: `1` to get the audio spectrum too.
- `oscilloscope`: `1` to get the oscilloscope trace too.

`receiver` and `every` apply to all three. Without `audio` and `oscilloscope` the feed is what it was before they were added, and an older server ignores them.

With `ack=1` the server never has more than 16 rows on their way, about 14 KB, or 16 more for each of `audio` and `oscilloscope`. When the network can't keep up it leaves rows out, and sends a new one when there is room. Without it, rows can pile up in the network's own buffers, where they arrive late and hold up the audio on the same link. The viewer counts the binary messages it has received since it connected, and sends the total as a binary message of 4 bytes (uint32, little-endian), at least once every 4 rows. A server from before this was added ignores both.

**Text messages** come once a second: the state of the link, as JSON with `picoConnected`, `message`, `framesPerSecond`, `packetsMissed`, `firmware`, `notSent` and `packetsDamaged` (of those missed, the ones that arrived damaged over the serial link; null over USB). `packetsMissed` leaves out the first 6 seconds after the server opens the port, so it doesn't count rows from before the server was listening.

**Binary messages** are one row of one receiver each. Numbers are little-endian. The first byte says which kind: 1 for the spectrum, 2 for the audio spectrum and 3 for the oscilloscope. Ignore any other kind, but count it.

A spectrum row has 882 bytes:

| Offset | Type | Meaning |
|---|---|---|
| 0 | uint8 | Kind, 1 |
| 1 | uint8 | 0 Main, 1 Sub |
| 2 | uint8 | 1 if the frequencies make sense |
| 3 | uint8 | 0 Cursor, 1 Center, 2 Fix, 255 unknown |
| 4 | uint32 | Sequence: counts the radio's frames. Main and Sub of one frame share it |
| 8 | uint32 | VFO, Hz |
| 12 | uint32 | Centre frequency, Hz |
| 16 | uint32 | Span, Hz |
| 20 | uint32 | Passband marker, Hz |
| 24 | uint16 | Number of points, 850 |
| 26 | uint16 | Points that the span covers, 791 |
| 28 | uint16 | The point of the centre frequency, 425 |
| 30 | uint16 | Zero |
| 32 | bytes | The points, low frequency first, higher for stronger, about 0.42 dB a step |

The frequency of point *i* is `centre + (i - centrePoint) * span / spanPoints`.

An audio spectrum row has 216 bytes:

| Offset | Type | Meaning |
|---|---|---|
| 0 | uint8 | Kind, 2 |
| 1 | uint8 | 0 Main, 1 Sub |
| 2 | uint8 | The attenuator setting of this display on the radio, 0 to 2, shared by both receivers. It isn't the receiver's ATT |
| 3 | uint8 | Zero |
| 4 | uint32 | Sequence, the same as in the spectrum row of the same frame |
| 8 | uint16 | Number of points, 200 |
| 10 | uint16 | Zero |
| 12 | uint16 | Hertz from one point to the next, 20 |
| 14 | uint16 | Zero |
| 16 | bytes | The points, from 0 Hz up, higher for stronger. The first two can stand at a fixed high level |

An oscilloscope row has 416 bytes:

| Offset | Type | Meaning |
|---|---|---|
| 0 | uint8 | Kind, 3 |
| 1 | uint8 | 0 Main, 1 Sub |
| 2 | uint8 | The attenuator setting of this display on the radio, 0 to 2, shared by both receivers. It isn't the receiver's ATT, and it is separate from the audio spectrum's |
| 3 | uint8 | The radio's time setting, 0 to 5 for 1, 3, 10, 30, 100 and 300 ms, also shared |
| 4 | uint32 | Sequence, as above |
| 8 | uint16 | Number of columns, 200 |
| 10 | 6 bytes | Zero |
| 16 | bytes | For each column, the highest and then the lowest sample. 128 is no signal |

Checked on the FTdx101D on 2026-12-29: with the receiver's ATT stepped from off to 18 dB and back, byte 2 didn't change in either kind of row, and it read 2 in the audio spectrum and 1 in the oscilloscope at the same time. So it is each display's own level setting, as Colin's library names it (`FftAttenuator`, `OscAttenuator`), not the receiver's attenuator.

In recordings from Colin's radios the audio is in every frame, whatever the radio's screen shows, but it changes only about 20 times a second.

Both receivers at the full rate take about 45 KB a second (0.36 Mbit/s). The audio spectrum adds about 0.09 Mbit/s to that, and the oscilloscope about 0.17. `receiver=main&every=5` takes about a tenth. A viewer that can't keep up loses rows. With `ack=1` it also never falls far behind.

## Testing without a radio

`dotnet test host/tests/ShackCat.Server.Tests` tests the library, its connection to the server's feed, and tuning, bands and modes against a stand-in for the CAT port, on Windows or the Pi.

`host/tests/spectrum/run.sh` tests all this on the Pi with a simulated Pico and a separate server. `host/tests/spectrum/fakepico.py` can also play one of Colin's recordings.
