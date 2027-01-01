# Roadmap

Tick items as they are finished. Notes and findings go in the linked docs.

Primary objective: reliability (no packet drops or audio dropouts, controlled latency). Order of work since 2026-12-13: audio and CAT over USB first, Pico/ACC spectrum last. See [CLAUDE.md](../CLAUDE.md).

## Where we are (2027-01-01)

- **Working on the real radio:** receive and transmit audio, CAT for other programs, the dashboard, and the live spectrum and audio spectrum from a Pico 2 on the Pi's GPIO header, with no USB cable between them.
- **Fixed since 2026-12-24:** transmit releases lost over a broken link. The cause was confirmed, and the fix tested, on a dummy load.
- **New since 2026-12-24:** tuning, band and mode in the client's spectrum window, and a server that leaves the radio alone while nothing happens, so that its screen saver can start.
- **101Cats** works with ShackCat directly: CAT, spectrum, and audio in both directions. This is for its Version 2, not released yet.
- **Next for the hardware:** make the [ACC cable](ShackCat-ACC-Pinout.md) and the finished board, then a 12-hour run.
- **Next for the software:** a shared audio library under the BSD licence, as the spectrum library is, now on a branch.
- **Not started:** the original Yaesu protocol, for which the SCU-LAN10's traffic has to be captured first.

What we found out on the way is in [lessons-learned.md](lessons-learned.md).

## Phase 0: Scaffolding
- [x] Repository layout, README, .gitignore, .editorconfig (no `var`)
- [x] .NET 10 host solution and Pico SDK firmware skeleton
- [x] Machine-specific settings via environment variables
- [x] CLAUDE.md and this roadmap
- [x] Choose the project licence: GPL-3.0, matching mm5agm's firmware

## Phase 1: Audio and CAT research
- [x] Move the radio's USB cable from the SCU-LAN10 to the Pi 4B; confirm the CAT serial ports and USB audio device appear
- [x] Confirm CAT over USB settings and command set ([cat.md](cat.md))
- [x] Confirm USB audio format and sample rate ([audio.md](audio.md))
- [ ] Capture SCU-LAN10 network traffic between the original unit and a client ([scu-lan10-protocol.md](scu-lan10-protocol.md))
- [ ] Decode framing, handshake/login, keep-alive, and stream types (CAT, audio, spectrum); note the network audio format
- [ ] Record where the SCU-LAN10 drops packets or audio, as a baseline to beat

## Phase 2: Pi 4B audio and CAT server
- [x] Instrumentation: sequence numbers, drop/underrun counters and logging on every stream, from the first build
- [ ] Protocol library: message types and encode/decode, with unit tests
- [x] CAT passthrough over USB serial, and Hamlib network CAT
- [x] Bi-directional audio over USB audio, with buffering tuned for low latency and no underruns
- [x] Network server: client sessions, multiplexing CAT and audio
- [ ] Original Yaesu protocol mode
- [ ] Enhanced protocol mode, selectable by configuration (one mode at a time). Our own audio, CAT and spectrum links work; there is no choice of mode yet
- [x] Web dashboard, with a transmit lock and PSU control
- [x] Windows client, with four saved profiles
- [x] Run as a systemd service; deployment script in `tools/`

## Phase 3: Integration and reliability
- [x] 101Cats over our own links: CAT, transmit checks on a dummy load, and audio (2026-12-28)
- [ ] Interop testing with 101Cats (original mode)
- [ ] Latency and dropout measurements against the SCU-LAN10 baseline
- [ ] Long soak tests; every drop located to radio, Pi or network from the logs
- [x] Transmit releases over a broken link: fixed, and tested on the radio into a dummy load (2026-12-25, [transmit.md](transmit.md))
- [x] No polling while the radio is at rest, so that its screen saver can start. Tested on the radio alone, with 101Cats, and with 101Cats and WSJT-X (2026-12-27, [cat.md](cat.md#leaving-the-radio-alone))
- [ ] Documentation for building and installing

## Phase 4: Pico 2W spectrum capture (port of mm5agm's ESP32 firmware)
- [x] Capture design written up ([pico-capture-design.md](pico-capture-design.md))
- [x] Pico to Pi 4B link: USB CDC with Colin's packet format, so `YaesuAccScope` runs unchanged on the Pi
- [x] Firmware builds for Pico 1 (RP2040) as well as Pico 2W, via `PICO_BOARD`
- [x] Study mm5agm's ESP32 work (frame layout, scope traces, wiring) and note what carries over ([acc-spectrum-interface.md](acc-spectrum-interface.md))
- [x] Confirm the ACC frame format and 3.3 V levels on our FTdx101D (2026-12-24)
- [x] Martin: check levels and timings on the FTdx101D with a scope (2026-12-24)
- [x] ACC wiring to the Pico 2W on a breadboard
- [ ] Make the ACC cable, and fit its socket to the case: [ShackCat-ACC-Pinout.md](ShackCat-ACC-Pinout.md)
- [x] Pico 2W connected to the Pi 4B and flashed; the Pi builds the firmware too
- [x] PIO + DMA capture with CS-rise frame end and triple buffering
- [x] USB CDC output: packets, status text, `2`/`3`/`i` commands
- [x] Heartbeat link in firmware, so the radio streams only while the Pico is connected to the Pi (checked against the simulated radio)
- [x] Edge counting with PWM slices (checked on DATA1 at 100,000 a second; the 2 MHz clock waits for the radio)
- [x] Self-test: a second state machine plays the radio, compare byte for byte. One hour on 2026-12-16: 89,999 frames, none missing, no wrong bytes
- [x] Read the Pico on the Pi with `YaesuAccScope` 0.4.1: frames and status
- [x] Serial link to the Pi in place of USB, in the firmware and the server ([pico-capture-design.md](pico-capture-design.md#link-to-the-pi-usb-or-serial-in-the-finished-unit))
- [x] Build the finished unit's board ([pico-board-wiring.md](pico-board-wiring.md)), and run it over USB (2026-12-31), then over the serial link (2027-01-01)
- [x] One hour over the serial link on the radio, with audio and CAT (2027-01-01): 90,007 rows from each receiver, none missing or damaged
- [x] Live test on the radio (2026-12-24): 25 rows a second from both receivers, matching CAT and the radio's own scope
- [x] 70-minute run on the radio, with audio and CAT (2026-12-24): 105,009 rows from each receiver, none missing ([acc-spectrum-interface.md](acc-spectrum-interface.md#confirmed-on-our-ftdx101d-2026-12-24))
- [ ] 12-hour soak on the radio, which also checks the falling-edge sampling over time
- [x] Don't count the rows from before the server opened the Pico's port as lost (about 625 at each cold start)
- [x] Spectrum input from the Pico, and a live spectrum page in the browser ([spectrum.md](spectrum.md)). Tested with a simulated Pico
- [x] Spectrum library for C# programs (`ShackCat.Spectrum`), and a spectrum window in the Windows client
- [x] Audio spectrum and oscilloscope in the feed and the library, sent only on request, and the audio spectrum in the Windows client ([spectrum.md](spectrum.md)). Tested with recordings and a simulated Pico
- [x] Check the audio spectrum on the radio (2026-12-25): 20 Hz a point, right to about 3 Hz with generator tones in LSB and USB. The attenuator byte is each display's own setting, not the receiver's ATT (checked 2026-12-29)
- [x] Tuning with the mouse in the Windows client's spectrum window ([spectrum.md](spectrum.md#tuning-with-the-mouse)). Tested with a simulated radio
- [x] Tried on the radio by Martin (2026-12-25)
- [x] Band and mode for each receiver in the same window, with our own band memory ([spectrum.md](spectrum.md#band-and-mode)). Tested with a simulated radio
- [x] Tried on the radio by Martin (2026-12-25)
- [ ] Oscilloscope display in the Windows client, if wanted
- [x] Spectrum in 101Cats, with that library
- [ ] Spectrum input from the Pico in the Pi server, in both protocol modes
- [ ] Long soak with 101Cats and all three streams

