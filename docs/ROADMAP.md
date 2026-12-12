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
- [ ] Characterise the ACC spectrum signal: pinout, levels, clocking, data format, rate ([acc-spectrum-interface.md](acc-spectrum-interface.md))
- [ ] Confirm CAT over USB settings and command set ([cat.md](cat.md))
- [ ] Confirm USB audio format and sample rate, and SCU-LAN10 network audio format ([audio.md](audio.md))

## Phase 2: Pico 2W firmware
- [ ] Level shifting / interface circuit for the ACC signal
- [ ] PIO + DMA capture of spectrum frames
- [ ] Frame validation and buffering
- [ ] Pico to Pi 4B link (decide USB CDC, UART or Wi-Fi) and framing

## Phase 3: Pi 4B server
- [ ] Protocol library: message types and encode/decode, with unit tests
- [ ] Spectrum input from the Pico
- [ ] CAT passthrough over USB serial
- [ ] Bi-directional audio over USB audio
- [ ] Network server: client sessions, multiplexing CAT, audio and spectrum
- [ ] Run as a systemd service; deployment script in `tools/`

## Phase 4: Integration
- [ ] Interop testing with 101Cats
- [ ] Latency and stability soak tests
- [ ] Documentation for building and installing
