# Pico 2W capture design

How the Pico 2W captures the FTdx101's scope frames from the ACC socket and hands them to the Pi 4B. This is a port of Colin MM5AGM's ESP32-S3 firmware ([Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum), `firmware/src/main.cpp`), with the ESP32's SPI slave replaced by a PIO state machine. Signal facts below come from his `docs/scope-traces.md` and `docs/protocol.md` (measured on an FTdx101MP); our FTdx101D matches them (2026-12-24, [acc-spectrum-interface.md](acc-spectrum-interface.md#confirmed-on-our-ftdx101d-2026-12-24)).

## Boards

The firmware builds for two boards, chosen with `PICO_BOARD`:

| | Pico 2W (`pico2_w`) | Pico 1 (`pico`) |
|---|---|---|
| Chip | RP2350, 150 MHz | RP2040, 125 MHz default |
| Role | Target | Bench work until the Pico 2W arrives |
| SRAM | 520 KB | 264 KB (24 KB of frame buffers still fits easily) |
| PIO | 3 blocks | 2 blocks |
| GPIO | 5 V tolerant when powered (still treat as 3.3 V) | **Not 5 V tolerant**: 3.3 V maximum |
| LED | Via the CYW43 Wi-Fi chip | GP25 |

At 125 MHz a 250 ns clock half-cycle is still ~31 PIO cycles, so capture timing is ample on either chip. PIO, DMA, PWM edge counting, GPIO interrupts and TinyUSB are the same on both, so the capture path uses only APIs common to both. Anything using the CYW43 (LED on the 2W, any future Wi-Fi) sits behind `PICO_CYW43_SUPPORTED` / `CYW43_WL_GPIO_LED_PIN`. The pin choices below (GP3, GP5, GP7, GP9) are free on both boards.

## Goals

- Capture every frame, byte for byte, at 25 frames/s.
- Emit exactly Colin's USB packet format, so his LGPL-3.0 `YaesuAccScope` .NET library and viewer work unchanged against the Pico.
- Keep the Pico a dumb pipe: no decoding of the frame. Decoding lives on the Pi.
- Report edge counts per input, as Colin's firmware does, for wiring checks.

## The signal (FTdx101MP, from Colin's measurements)

| ACC pin | Signal | Behaviour |
|---|---|---|
| 2 | GND | |
| 3 | DATA1 | No data seen; monitored only |
| 4 | DATA2 | Serial data, MSB first, 0 to ~3.3 V |
| 5 | CLOCK | ~1.97 MHz, bursts of 8 clocks (one byte), a byte every ~8.9 to 9.0 µs. Rests low between bytes while streaming; idles high when not streaming. Edges ring to about +3.8 V / −0.6 V |
| 6 | CS | Low for each frame: 25.00 Hz, low ~36.5 ms, high ~3.45 ms. First clock ~4.07 µs after CS falls |
| 11 / 12 | CNT RX / CNT TX | Heartbeat. The radio sends `alive` once a second on pin 12 (~117.6 kbaud, 8.49 µs/bit) and only streams when it hears it back on pin 11 |

- Each CS-low period carries one 4096-byte frame (bytes 3102 to 4095 are always zero on the FTdx101).
- All lines are 3.3 V logic on the MP.
- Throughput: 25 × 4096 = 102,400 bytes/s, about 819,200 clock edges/s.

### Sampling edge: falling

DATA2 changes as CLOCK rises, so the firmware samples as CLOCK falls (Colin's SPI mode 2). Measured from the samples behind his scope traces (`captures/scope/`, the two "first-bytes" sets of 2026-11-13, 40 clock edges each):

| Edge | Distance to the nearest DATA2 change |
|---|---|
| CLOCK falling | at least 244 ns |
| CLOCK rising | often only 4 to 12 ns |

His trace write-up reads the bytes "on the rising clock edges", which gives the same bits on a clean trace because the old or new level is easy to pick out by eye, but leaves a receiver no margin. That fits his finding that mode 3 flips bits. Rising stays selectable with the `3` command, for bench checks.

## Wiring

The cable and its connectors are in [SCU-LAN101-ACC-Pinout.md](SCU-LAN101-ACC-Pinout.md). At the Pico:

| ACC pin | Signal | Pico 2W GPIO | Notes |
|---|---|---|---|
| 2 | GND | GND | No resistor |
| 6 | CS | GP5 | 470 Ω series |
| 5 | CLOCK | GP3 | 470 Ω series |
| 4 | DATA2 | GP7 | 470 Ω series |
| 3 | DATA1 | None | Left out: Colin found no data on it, and nothing here needs it. GP9 is kept for it but stays unconnected |
| 11 | CNT RX, into the radio | GP20 | 470 Ω series. The only pin the Pico drives |
| 12 | CNT TX, out of the radio | GP21 | 470 Ω series |

**No link wire between pins 11 and 12**: the firmware makes the link (below). A wire as well would have the radio and the Pico both driving the line.

**ACC pin 8 is the radio's 13.8 V**, through only a 3.15 A fuse inside the radio, and it sits next to pins 4, 7 and 12. Touching a signal pin it could damage the radio's logic before the fuse blows. Pins 9 and 10 are PTT and SEND on the schematic. From Colin's [fuse-risk.md](https://github.com/mm5agm/Yaesu_ACC_Spectrum/blob/main/docs/fuse-risk.md): leave pins 1, 3, 7, 8, 9, 10 and 13 unconnected, and insulate any that have a wire, check pin 8 is open to every other pin with a meter before plugging in, and plug and unplug only with the radio's power supply off.

- Odd GPIOs are PWM "B" channels, which can count rising edges in hardware (see Diagnostics). PIO reads any GPIO, so the same pins serve both.
- Avoid GP23, GP24, GP25 and GP29: the Pico 2W's CYW43 Wi-Fi chip uses them.
- 470 Ω series resistors, as Colin uses, limit current through the input clamp diodes during the ringing overshoot. Keep the RP2350's default input Schmitt triggers on to ride through the ringing.
- No level shifting: the 101D matched the MP when Martin checked it with an oscilloscope on 2026-12-24.

## Capture: PIO + DMA

The RP2350's hardware SPI (PL022) in slave mode expects CS to toggle between frames of 4 to 16 bits, so it can't take one 4096-byte transfer under a single CS low. A PIO state machine can.

PIO program (one state machine, autopush at 8 bits, shift left so MSB comes first, input pins based at DATA2):

```
.program acc_capture_falling
    wait 1 gpio CS          ; never start part-way through a frame
    wait 0 gpio CS
.wrap_target
    wait 1 gpio CLK
    wait 0 gpio CLK
    in pins, 1              ; sample DATA2; autopush every 8 bits
.wrap
```

(For rising-edge sampling the two CLOCK `wait`s swap. The program is chosen at start-up from the saved mode. Both are in `firmware/pico2w/src/acc.pio`.)

- PIO clock: full system clock (150 MHz on RP2350, 125 MHz on RP2040). A clock half-cycle is ~250 ns, i.e. ~37 or ~31 PIO cycles, so the 2-cycle input synchroniser and wait latency are well inside the margin.
- DMA: one channel, paced by the state machine's RX DREQ, 8-bit transfers from the RX FIFO into the current frame buffer, transfer count = buffer size (8192 bytes, twice a frame, as Colin does, so a longer frame shows as longer rather than cut).

### Frame boundaries

- A GPIO interrupt on CS rising edge ends the frame. The handler:
  1. reads how many bytes the DMA channel has written (buffer size minus remaining count);
  2. aborts the channel, and restarts the state machine (clear FIFOs, clear ISR, jump to `start`) so each frame starts bit-aligned;
  3. marks the buffer full, with flag bit 0 set if the count reached the buffer size;
  4. points the DMA at the next free buffer and re-arms it.
- The 3.45 ms CS-high gap leaves ample time for this.
- A frame shorter or longer than 4096 bytes is sent as captured; the Pi decides what to do with it.

### Buffering

- Three 8 KB frame buffers in a ring: one filling, one being sent, one spare. 24 KB of the RP2350's 520 KB SRAM.
- If no buffer is free when CS rises (the Pi isn't reading), drop the new frame, increment "not sent", and still consume a sequence number so the Pi sees the gap. This matches Colin's "whole packet or nothing" rule.

## Heartbeat link

Once a second the radio sends `alive` and a zero byte on pin 12, and it streams only while that comes back on pin 11. Colin's build links the pins with a wire. Here a PIO state machine copies GP21 to GP20 a few cycles behind, so it works like the wire at any baud rate, and the firmware can switch it:

- On while USB to the Pi is up. Off otherwise: GP20 becomes an input and the radio stops streaming after two or three seconds. The same happens if the Pico resets or loses power.
- GP20 is high only while the radio holds pin 12 high, so a radio that is switched off isn't fed through pin 11.
- Bursts heard are counted, and the status text says `heartbeats n linked` (or `not linked`).

## Pulls

CLOCK, DATA2 and DATA1 are plain inputs with no pulls. CS alone has the Pico's weak pull-up, so that noise on an unconnected input isn't taken for frames.

## Link to the Pi: USB now, UART in the finished unit

Martin's decision (2026-12-16): develop over USB, and move to a hardware UART for the finished product, which needs no USB cable between the two boards. Nothing below for the UART is built or tested yet.

The load is 25 frames x 4104 bytes = 102,600 bytes/s. At 8N1 that needs 1.03 Mbaud, so 2 Mbaud leaves about half spare.

| Signal | Pico (UART0) | Pi 4B (PL011) |
|---|---|---|
| Pico to Pi data | GP16 TX | GPIO15 RXD |
| Pi to Pico data | GP17 RX | GPIO14 TXD |
| Pi ready to receive | GP18 CTS | GPIO17 RTS |
| Pico ready to receive | GP19 RTS | GPIO16 CTS |
| Ground | GND | GND |

**Keep GP16 to GP19 free** when wiring the ACC socket. UART0's other pins won't do: GP3 is CLOCK. Both boards use 3.3 V logic.

What changes with the link, and what doesn't:

- Unchanged: the capture, the packets and everything from the server's decoded frames to the viewers.
- Firmware: packets leave through `send_packet()` only. USB has its own buffer for three frames; the UART needs one, sent by DMA.
- Errors: USB checks and repeats its data, a UART doesn't. Packets need a CRC, which Colin's format lacks, so it would be a new packet version, or a trailer that the Pi checks and removes.
- Server: the port is opened in `SpectrumLink.ReadAsync()` only. `AccSerialReader` opens ports at a fixed 115200 baud, which USB ignores and a UART doesn't, so for the UART the server opens the port itself and feeds the library's `AccPacketReader`.
- Heartbeat link: it's now on while USB is up. Over a UART the Pico needs another sign that the Pi is there, such as the Pi's RTS or a regular message.
- Power and flashing both come through USB today. The finished unit needs 5 V to the Pico's VSYS, and a way to update the firmware: the Pico's debug (SWD) pins from the Pi, or an accessible USB socket. **Don't power VSYS from the Pi while USB is connected** without the diode shown in the Pico 2 W datasheet.
- Pi: GPIO14 and 15 aren't set up as a serial port. Its fast UART (PL011) serves Bluetooth by default, so it needs `dtoverlay=disable-bt`, flow control turned on, and the serial console taken off it.

## Output: Colin's packet format over USB CDC

TinyUSB CDC (Pico SDK) on the Pico's USB port, which also powers it from the Pi. Full-speed USB (12 Mbit/s) easily carries 102 KB/s.

Packet = 8-byte header + payload:

| Byte | Value |
|---|---|
| 0-1 | `Y` `A` |
| 2 | Type: `F` frame, `T` status text |
| 3 | Flags: bit 0 = frame filled the buffer, may be cut short |
| 4-5 | Payload length, uint16 LE |
| 6-7 | Sequence number, uint16 LE; counts every packet made, including dropped ones |

- Write a packet only if the CDC TX FIFO has room for all of it; otherwise drop it whole and count it.
- Status text every 5 s and on `i`, starting `ACC pipe: version x.y.z, SPI mode n, frames …, bytes …, cut short …, not sent …, DATA1 n, up n s, edges/s CS n CLOCK n DATA2 n DATA1 n`, the same fields as Colin's version 2 so his parsers keep working. (Wi-Fi fields from his version 3 are omitted: the Pico 2W's radio is unused for now.)
- A command counts only with 0.1 s of silence either side. When Linux opens a serial port it echoes what it receives until the program turns echo off, so the Pico's own frames come back to it; without this rule the `2`s and `3`s in them restarted it (found on 2026-12-16).
- Commands, one byte each: `2` / `3` select the sampling edge (saved in flash, then restart, mirroring Colin's SPI mode command); `i` sends status; others ignored.
- USB IDs: don't reuse Espressif's 303A:1001. Use Raspberry Pi's VID (2E8A) with the Pico SDK's default CDC PID for development, and apply for a free PID from Raspberry Pi or pid.codes before release. Check whether `YaesuAccScope` finds the board by VID/PID; if so, on the Pi we pass the port explicitly (`SCULAN101_PICO_PORT`, e.g. `/dev/ttyACM0`) or add a udev symlink.

## Diagnostics

- Edge counts per second on CS, CLOCK, DATA2 and DATA1. Option A: PWM slices in rising-edge counting mode on the odd (B-channel) pins, read every 10 ms and accumulated across the 16-bit wrap, exactly as Colin does with the ESP32 PCNT. Option B: a second PIO state machine; only needed if a pin can't be a PWM B input.
- Expected while streaming: CS 25, CLOCK ~819,200, DATA2 thousands, DATA1 0. With pin 3 left out, GP9 floats, so ignore its level and any DATA1 edges: they are noise.
- On-board LED (through the CYW43 on the Pico 2W, GP25 on the Pico 1): slow blink when streaming, steady when no frames for over a second.

## Error handling

| Condition | Response |
|---|---|
| No CS edges for 1 s | Status reports zero edges; LED shows "no frames". The heartbeat count shows which: not rising means the radio is off or pin 12 is open; rising means pin 11 or the SPI wires |
| Frame count reaches buffer size | Send with flag bit 0, count "cut short" |
| CDC not open or Pi not reading | Drop whole packets, count "not sent", keep sequence numbers moving |
| DMA or SM fault | Watchdog (2 s) resets the Pico; the Pi sees a sequence restart |

## Bench test plan

1. **Self-test with a synthetic source.** The `scu_lan101_selftest` firmware adds a second PIO state machine that plays the radio: CS, CLOCK and DATA2 at 1.97 MHz, 8-clock bursts, 9 µs per byte, 25 Hz, with DATA2 changing as CLOCK rises. It drives the same pins the capture reads, so no jumpers are needed, and **it must never run on a Pico wired to the radio**. Every frame is numbered and different, and `tools/check_pico_capture.py --self-test` compares each byte. Run for an hour: zero gaps in the sequence, zero mismatches. It also sends the heartbeat on GP21 and checks each bit on GP20. It puts 100,000 pulses a second on DATA1 to check the edge counting; the other three counters read 0, because the simulated radio has their pins.
2. **Library check.** On the Pi, read the Pico with `YaesuAccScope` (`AccSerialReader` on `/dev/ttyACM0`) and confirm frames decode: Main row, VFO, span.
3. **Radio levels.** Martin checks CS, CLOCK, DATA2 and the heartbeat on the 101D with a scope before connecting: levels at 3.3 V, 25 Hz CS, ~1.97 MHz clock. *Done 2026-12-24: all as Colin documents.*
4. **Live radio.** Connect the Pico; confirm edge counts, then compare decoded VFO and span to the radio's display; confirm falling-edge sampling. *Done 2026-12-24 for frame rate, frequencies and picture.*
5. **Soak.** 12 hours on the radio with the Pi reading: no gaps, no cut-short frames.

## Open questions

- What the radio sends while transmitting (unknown in Colin's notes).
- PID allocation for release.
