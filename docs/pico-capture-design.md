# Pico 2W capture design

How the Pico 2W captures the FTdx101's scope frames from the ACC socket and hands them to the Pi 4B. This is a port of Colin MM5AGM's ESP32-S3 firmware ([Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum), `firmware/src/main.cpp`), with the ESP32's SPI slave replaced by a PIO state machine. Signal facts below come from his `docs/scope-traces.md` and `docs/protocol.md` (measured on an FTdx101MP); they are to be confirmed on our FTdx101D, which is expected to match because the SCU-LAN10 works identically on both.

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

### Sampling edge: to confirm on the bench

Colin's sources differ on the sampling edge. The scope-trace write-up decodes the first bytes "on the rising clock edges, MSB first". The firmware uses ESP32 SPI mode 2 and notes that mode 3 flips bits because the radio changes DATA2 on the edge mode 3 samples on. ESP32 slave timing quirks may explain the difference. PIO makes this a one-instruction change, so the firmware will support both, selected at runtime with Colin's existing `2` / `3` commands, and the bench test settles the default (start with rising, per the traces).

## Wiring

| ACC pin | Signal | Pico 2W GPIO | Notes |
|---|---|---|---|
| 2 | GND | GND | No resistor |
| 6 | CS | GP5 | 470 Ω series |
| 5 | CLOCK | GP3 | 470 Ω series |
| 4 | DATA2 | GP7 | 470 Ω series |
| 3 | DATA1 | GP9 | 470 Ω series; monitor only |
| 11 ↔ 12 | Heartbeat loop | (none) | Link wire on the breakout, as in Colin's build. The Pico never drives it |

- Odd GPIOs are PWM "B" channels, which can count rising edges in hardware (see Diagnostics). PIO reads any GPIO, so the same pins serve both.
- Avoid GP23, GP24, GP25 and GP29: the Pico 2W's CYW43 Wi-Fi chip uses them.
- 470 Ω series resistors, as Colin uses, limit current through the input clamp diodes during the ringing overshoot. Keep the RP2350's default input Schmitt triggers on to ride through the ringing.
- No level shifting if the 101D measures at 3.3 V like the MP. Martin will check levels and timings on the 101D before connecting the Pico; if any line exceeds ~3.6 V, add level shifting first.

## Capture: PIO + DMA

The RP2350's hardware SPI (PL022) in slave mode expects CS to toggle between frames of 4 to 16 bits, so it can't take one 4096-byte transfer under a single CS low. A PIO state machine can.

PIO program (one state machine, autopush at 8 bits, shift left so MSB comes first, input pins based at DATA2, `jmp pin` set to CS):

```
.program acc_capture
start:
    wait 0 gpio CS          ; wait for the frame to begin
bitloop:
    wait 0 gpio CLK         ; for rising-edge sampling: wait low, then high
    wait 1 gpio CLK
    in pins, 1              ; sample DATA2; autopush every 8 bits
    jmp bitloop
```

(For falling-edge sampling the two `wait`s swap. The program is chosen at start-up, or patched in instruction memory, from the saved mode.)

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
- Commands, one byte each: `2` / `3` select the sampling edge (saved in flash, then restart, mirroring Colin's SPI mode command); `i` sends status; others ignored.
- USB IDs: don't reuse Espressif's 303A:1001. Use Raspberry Pi's VID (2E8A) with the Pico SDK's default CDC PID for development, and apply for a free PID from Raspberry Pi or pid.codes before release. Check whether `YaesuAccScope` finds the board by VID/PID; if so, on the Pi we pass the port explicitly (`SCULAN101_PICO_PORT`, e.g. `/dev/ttyACM0`) or add a udev symlink.

## Diagnostics

- Edge counts per second on CS, CLOCK, DATA2 and DATA1. Option A: PWM slices in rising-edge counting mode on the odd (B-channel) pins, read every 10 ms and accumulated across the 16-bit wrap, exactly as Colin does with the ESP32 PCNT. Option B: a second PIO state machine; only needed if a pin can't be a PWM B input.
- Expected while streaming: CS 25, CLOCK ~819,200, DATA2 thousands, DATA1 0.
- On-board LED (through the CYW43 on the Pico 2W, GP25 on the Pico 1): slow blink when streaming, steady when no frames for over a second.

## Error handling

| Condition | Response |
|---|---|
| No CS edges for 1 s | Status reports zero edges; LED shows "no frames". Usually heartbeat link off or radio off |
| Frame count reaches buffer size | Send with flag bit 0, count "cut short" |
| CDC not open or Pi not reading | Drop whole packets, count "not sent", keep sequence numbers moving |
| DMA or SM fault | Watchdog (2 s) resets the Pico; the Pi sees a sequence restart |

## Bench test plan

1. **Self-test with a synthetic source.** A second PIO state machine on the same Pico (or a second Pico) replays a frame file from Colin's `captures/` as CS/CLOCK/DATA2 at 1.97 MHz, 8-clock bursts, 9 µs per byte, 25 Hz, looped back to the capture pins with jumpers. The Pi (or a PC) checks every received frame against the file byte for byte, for both sampling edges. Run for an hour: zero gaps in the sequence, zero mismatches.
2. **Library check.** On the Pi, read the Pico with `YaesuAccScope` (`AccSerialReader` on `/dev/ttyACM0`) and confirm frames decode: Main row, VFO, span.
3. **Radio levels.** Martin checks CS, CLOCK, DATA2, DATA1 and the heartbeat on the 101D with a scope before connecting: levels at 3.3 V, 25 Hz CS, ~1.97 MHz clock.
4. **Live radio.** Connect the Pico; confirm edge counts, then compare decoded VFO and span to the radio's display; settle the default sampling edge.
5. **Soak.** 12 hours on the radio with the Pi reading: no gaps, no cut-short frames.

## Open questions

- Sampling edge default (rising per traces, vs Colin's firmware's mode 2).
- Whether the 101D's frame layout matches the MP's byte for byte.
- What the radio sends while transmitting (unknown in Colin's notes).
- PID allocation for release.
