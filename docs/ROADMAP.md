# Roadmap

Tick items as they are finished. Notes and findings go in the linked docs.

## Phase 0: Scaffolding
- [x] Repository layout, README, .gitignore, .editorconfig (no `var`)
- [x] .NET 10 host solution and Pico SDK firmware skeleton
- [x] Machine-specific settings via environment variables
- [x] CLAUDE.md and this roadmap

## Phase 1: Research
- [ ] Capture SCU-LAN10 network traffic between the original unit and a client ([scu-lan10-protocol.md](scu-lan10-protocol.md))
- [ ] Decode framing, handshake/login, keep-alive, and stream types (CAT, audio, spectrum)
- [ ] Study mm5agm's ESP32 work (frame layout, scope traces, wiring) and note what carries over ([acc-spectrum-interface.md](acc-spectrum-interface.md))
- [ ] Confirm the ACC frame format and 3.3 V levels on our FTdx101D (MP and FTDX10 are proven)
- [x] Choose the project licence: GPL-3.0, matching mm5agm's firmware
- [ ] Confirm CAT over USB settings and command set ([cat.md](cat.md))
- [ ] Confirm USB audio format and sample rate, and SCU-LAN10 network audio format ([audio.md](audio.md))

## Phase 2: Pico 2W firmware (port of mm5agm's ESP32 firmware)
- [x] Capture design written up ([pico-capture-design.md](pico-capture-design.md))
- [x] Pico to Pi 4B link: USB CDC with Colin's packet format, so `YaesuAccScope` runs unchanged on the Pi
- [x] Firmware builds for Pico 1 (RP2040) as well as Pico 2W, via `PICO_BOARD`
- [ ] Martin: check levels and timings on the FTdx101D with a scope
- [ ] ACC wiring to the Pico 2W: GP3 CLOCK, GP5 CS, GP7 DATA2, GP20 CNT RX (ACC 11), GP21 CNT TX (ACC 12), 470 ohm series, no link wire between 11 and 12; pin 8 (13.8 V) insulated
- [x] Pico 2W connected to the Pi 4B and flashed; the Pi builds the firmware too
- [x] PIO + DMA capture with CS-rise frame end and triple buffering
- [x] USB CDC output: packets, status text, `2`/`3`/`i` commands
- [x] Heartbeat link in firmware, so the radio streams only while the Pico is connected to the Pi (checked against the simulated radio)
- [x] Edge counting with PWM slices (checked on DATA1 at 100,000 a second; the 2 MHz clock waits for the radio)
- [x] Self-test: a second state machine plays the radio, compare byte for byte. One hour on 2026-12-16: 89,999 frames, none missing, no wrong bytes
- [x] Read the Pico on the Pi with `YaesuAccScope` 0.4.1: frames and status
- [ ] Finished unit: hardware UART to the Pi in place of USB (GP16 to GP19 kept free for it)
- [ ] Live test on the radio; confirm falling-edge sampling; 12-hour soak

## Phase 3: Pi 4B server
- [ ] Protocol library: message types and encode/decode, with unit tests
- [x] Spectrum input from the Pico, and a live spectrum page in the browser ([spectrum.md](spectrum.md)). Tested with a simulated Pico
- [ ] Spectrum in 101Cats (Martin, 2026-12-16: after the browser page)
- [x] Receive-only test server: live status and receive audio on a web page
- [x] Network CAT for WSJT-X (Hamlib rigctl): VFO A frequency and mode, transmit locked by default
- [x] Transmit audio and keying with safety stops, tested at 5 W into a dummy load ([transmit.md](transmit.md))
- [x] Transmit from WSJT-X on Windows through the Pi
- [x] Windows audio client: runs on the laptop over Wi-Fi, feeding WSJT-X
- [x] Radio power button in the Windows client
- [x] Four saved profiles in the Windows client, for switching between places ([client-profiles.md](client-profiles.md)). Not yet tried on the laptop
- [ ] Control of several clients (Martin's request):
  - one client at a time holds transmit and CAT control, with explicit take and release
  - each client can be set to receive only
  - a list of connected clients, with the ability to disconnect one remotely, from the Pi's web page or the controlling client
- [x] Audio over UDP as a second choice of link, each block repeated a little later (the delay is a client setting), so that lost packets cause no pause ([audio.md](audio.md#udp-audio-link))
- [x] Automatic buffer sized by the silence accepted, instead of the longest pause
- [ ] Accepted silence for transmit audio too, once receive has proved itself (Martin's request; the Pi uses 0 today)
- [ ] Choose the accepted silence from the radio's mode: little for FT8 and WSPR, more for CW and voice, where delay matters most
- [ ] Compare the UDP link with TCP on the shack PC and on the laptop over 5G
- [x] Narrow audio format for slow links, chosen separately for receive and transmit ([audio.md](audio.md#audio-formats))
- [ ] Try the narrow format on Windows, with FT8 decoding and over 5G
- [ ] Consider Opus compression for slow links, checking FT8 and WSPR decoding
- [x] Self-tuning audio buffers, receive and transmit, with a fixed option
- [x] Raw Yaesu CAT over the network, with guarded commands, and a COM port bridge in the Windows client ([cat.md](cat.md#raw-yaesu-cat-over-the-network))
- [x] Auto Information over raw CAT, for each program that asks for it
- [ ] Choose and try a virtual COM port driver on Windows
- [ ] Morse keying over the network (`KY`), which needs its own transmit checks because it has no audio
- [ ] Review the transmit lockouts in the client and server with Martin: they are hard to notice when transmit fails. Show the reason where it is seen, and look at which locks are needed
- [x] Bi-directional audio over USB audio
- [ ] Network server: client sessions, multiplexing CAT, audio and spectrum
- [x] Run as a systemd service; deployment script in `tools/` ([pi-setup.md](pi-setup.md))
- [x] Web dashboard: status, transmit lock, connected computers, restart and shutdown, with a password ([dashboard.md](dashboard.md))
- [x] Transmit safety tests against a simulated radio, in `host/tests/transmit`
- [x] Radio off and on button on the dashboard
- [x] PSU off and on from the dashboard, through a TP-Link Tapo smart socket (P304M), with unit tests ([psu-power-control.md](psu-power-control.md))
- [ ] Try PSU control on the real P304M once its settings are on the Pi
- [ ] Show the PSU's live power from the P304M (needs a per-socket energy call in TapoCSharp)
- [ ] User accounts, as on the SCU-LAN10, for friends on the VPN: listen only or transmit ([dashboard.md](dashboard.md#later-user-accounts))

## Phase 4: Integration
- [ ] Interop testing with 101Cats
- [ ] Latency and stability soak tests
- [ ] Documentation for building and installing
