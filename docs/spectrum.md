# Spectrum

The Pico 2W passes the radio's own scope frames to the Pi over USB ([pico-capture-design.md](pico-capture-design.md)). The server decodes them with Colin MM5AGM's `YaesuAccScope` library and sends them to whoever is viewing.

## Seeing it

Open `http://<Pi address>:8080/spectrum` in a browser, or follow the link on the dashboard. It's a test page: it shows what the radio sends and doesn't control anything.

- Main, Sub or both, each with a trace and a waterfall. The red line is the VFO. Point at a signal to read its frequency.
- **Automatic level** follows the noise floor. Without it, **Floor** sets the level at the bottom. **Range** sets how much is shown above it.
- **Smooth the trace** averages about the last four rows. The waterfall always shows the rows as they came.
- The horizontal lines are about 10 dB apart. The radio sends no absolute level, so they have no numbers.
- When you tune, older rows move so that a signal stays in one column.

The server reads the port in `SCULAN101_PICO_PORT`. Use the name under `/dev/serial/by-id/`, because `/dev/ttyACM0` can change when the Pico is plugged in again. The Pico can be unplugged and plugged in at any time.

When nothing arrives, the page and the dashboard say why:

| Message | Meaning |
|---|---|
| the Pico isn't connected | Unplugged, or the port's name is wrong |
| nothing heard from the radio | No heartbeat on ACC pin 12: the radio is off, or that wire is open |
| the radio is on but isn't sending its spectrum | The heartbeat arrives but no frames do: check ACC pins 4, 5, 6 and 11 |

## For programs

This is our own format, for our page and for trying things out. It isn't the SCU-LAN10's, which is still to be documented ([scu-lan10-protocol.md](scu-lan10-protocol.md)); 101Cats will need that, or an addition that reads this.

Open a WebSocket to `ws://<Pi address>:8080/spectrum-data`. Query:

- `receiver`: `main`, `sub` or `both` (the default).
- `every`: `1` for all 25 rows a second (the default), `2` for every other one, up to `25`.

**Text messages** come once a second: the state of the link, as JSON with `picoConnected`, `message`, `framesPerSecond`, `packetsMissed`, `firmware` and `notSent`.

**Binary messages** are one row of one receiver each, 882 bytes. Numbers are little-endian.

| Offset | Type | Meaning |
|---|---|---|
| 0 | uint8 | Version, 1. Ignore messages with another |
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

Both receivers at the full rate take about 45 KB a second (0.36 Mbit/s). `receiver=main&every=5` takes about a tenth of that. A viewer that can't keep up loses rows and doesn't fall behind.

## Testing without a radio

`host/tests/spectrum/run.sh` tests all this on the Pi with a simulated Pico and a separate server. `host/tests/spectrum/fakepico.py` can also play one of Colin's recordings.
