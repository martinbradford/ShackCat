# Roadmap

Tick items as they are finished. Notes and findings go in the linked docs.

Primary objective: reliability (no packet drops or audio dropouts, controlled latency). Order of work since 2026-12-13: audio and CAT over USB first, Pico/ACC spectrum last. See [CLAUDE.md](../CLAUDE.md).

## Phase 0: Scaffolding
- [x] Repository layout, README, .gitignore, .editorconfig (no `var`)
- [x] .NET 10 host solution and Pico SDK firmware skeleton
- [x] Machine-specific settings via environment variables
- [x] CLAUDE.md and this roadmap
- [x] Choose the project licence: GPL-3.0, matching mm5agm's firmware

## Phase 1: Audio and CAT research
- [ ] Move the radio's USB cable from the SCU-LAN10 to the Pi 4B; confirm the CAT serial ports and USB audio device appear
- [ ] Confirm CAT over USB settings and command set ([cat.md](cat.md))
- [ ] Confirm USB audio format and sample rate ([audio.md](audio.md))
- [ ] Capture SCU-LAN10 network traffic between the original unit and a client ([scu-lan10-protocol.md](scu-lan10-protocol.md))
- [ ] Decode framing, handshake/login, keep-alive, and stream types (CAT, audio, spectrum); note the network audio format
- [ ] Record where the SCU-LAN10 drops packets or audio, as a baseline to beat

## Phase 2: Pi 4B audio and CAT server
- [ ] Instrumentation: sequence numbers, drop/underrun counters and logging on every stream, from the first build
- [ ] Protocol library: message types and encode/decode, with unit tests
- [ ] CAT passthrough over USB serial
- [ ] Bi-directional audio over USB audio, with buffering tuned for low latency and no underruns
- [ ] Network server: client sessions, multiplexing CAT and audio
- [ ] Original Yaesu protocol mode
- [ ] Enhanced protocol mode, selectable by configuration (one mode at a time)
- [ ] Run as a systemd service; deployment script in `tools/`

## Phase 3: Integration and reliability
- [ ] Interop testing with 101Cats (original mode)
- [ ] Latency and dropout measurements against the SCU-LAN10 baseline
- [ ] Long soak tests; every drop located to radio, Pi or network from the logs
- [ ] Documentation for building and installing

## Phase 4: Pico 2W spectrum capture (port of mm5agm's ESP32 firmware)
- [x] Capture design written up ([pico-capture-design.md](pico-capture-design.md))
- [x] Pico to Pi 4B link: USB CDC with Colin's packet format, so `YaesuAccScope` runs unchanged on the Pi
- [x] Firmware builds for Pico 1 (RP2040) as well as Pico 2W, via `PICO_BOARD`
- [ ] Study mm5agm's ESP32 work (frame layout, scope traces, wiring) and note what carries over ([acc-spectrum-interface.md](acc-spectrum-interface.md))
- [ ] Confirm the ACC frame format and 3.3 V levels on our FTdx101D (MP and FTDX10 are proven)
- [ ] Martin: check levels and timings on the FTdx101D with a scope
- [ ] ACC wiring to the Pico 2W: GP3 CLOCK, GP5 CS, GP7 DATA2, GP9 DATA1, 470 ohm series, heartbeat link 11-12
- [ ] PIO + DMA capture with CS-rise frame end and triple buffering
- [ ] USB CDC output: packets, status text, `2`/`3`/`i` commands
- [ ] Edge counting with PWM slices
- [ ] Self-test: replay Colin's captures through a second state machine, compare byte for byte
- [ ] Live test on the radio; settle the sampling edge; 12-hour soak
- [ ] Spectrum input from the Pico in the Pi server, in both protocol modes
- [ ] Spectrum interop with 101Cats; soak with all three streams
