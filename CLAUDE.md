# CLAUDE.md

Standing rules for Claude when working in this repository. Progress lives in [docs/ROADMAP.md](docs/ROADMAP.md); update it when a step is finished.

## Project

ShackCat: a home-grown replacement for the Yaesu SCU-LAN10 network interface for the FTdx101D.
- `firmware/pico2w`: Pico 2W firmware, **C/C++ with the Pico SDK** (CMake; board from `PICO_BOARD`: `pico2_w` default, `pico2` for the finished unit, `pico` or `pico_w` for a Pico 1 on the bench). Keep the capture path to APIs common to RP2040 and RP2350; CYW43/Wi-Fi code must be conditional. Captures spectrum data from the radio's ACC socket and forwards it to the Pi 4B. Last phase of the roadmap.
- `host`: Pi 4B software, **C# / .NET 10**, solution `host/ShackCat.slnx`.
  - `ShackCat.Protocol`: SCU-LAN10 protocol library. Keep it **free of I/O** (no sockets, serial, audio, files) so it can be unit-tested on Windows.
  - `ShackCat.Spectrum`: library for reading and picturing the spectrum feed, for our client and for 101Cats (Avalonia). **BSD-3-Clause**, unlike the rest: no code from Colin's GPL work, no references to our other projects, no packages, no UI, nothing Windows-only. Targets net8.0.
  - `ShackCat.Audio`: library that carries the audio over the network (buffer, packets, `AudioReceiver`, `AudioSender`), for the server, our client and 101Cats. **BSD-3-Clause**, with the same restrictions as `ShackCat.Spectrum`; .NET 10. 101Cats holds a copy: change it here first, then copy it there.
  - `ShackCat.Server`: the executable; owns all hardware and network I/O.
  - `ShackCat.Client`: Windows audio client (WinForms).
- `docs`: protocol, ACC spectrum, CAT and audio notes; `ROADMAP.md` tracks progress.
- `docs/ftdx10.md` and `docs/ft-710.md`: read the one that fits first if the radio is an FTDX10 or an FT-710. Neither is supported yet, and the server refuses to transmit with them. Don't let it accept another radio's ID until its transmit checks have been written and tried on that radio ([transmit.md](docs/transmit.md#other-radios)).
- `tools`: helper scripts and env templates.
- `third_party/tapo-csharp`: git submodule (TapoCSharp, MIT) for the PSU's Tapo smart socket. Leave its code as it is; changes belong in its own repository. Our style rules are switched off for `third_party`.

## Objective and priorities

- **Primary objective: reliability.** The point of the project is to own the interface code, fix the SCU-LAN10's intermittent packet drops and audio dropouts, and control latency. Follow the SCU-LAN10 protocol unless there is good reason not to, but never reproduce its flaws for the sake of compatibility.
- **Two protocol modes, one at a time.** The Pi 4B server offers the original Yaesu (SCU-LAN10) protocol for existing clients such as 101Cats, and a new enhanced protocol where we fix its shortcomings. The mode is selected by configuration; the two never run simultaneously.
- **Instrument from day one.** Sequence numbers, drop and underrun counters, and logging on every stream, so a drop can be pinned to the radio, the Pi or the network.
- **Order of work (2026-12-13):** audio and CAT over the radio's USB cable (moved from the SCU-LAN10 to the Pi 4B) come first. Pico/ACC spectrum capture is the last phase; it is proven possible by Colin's work, so it waits until audio performance is acceptable.

## Prior work: ACC spectrum decoding

The primary source for the ACC spectrum interface is Colin MM5AGM's **Yaesu_ACC_Spectrum** (https://github.com/mm5agm/Yaesu_ACC_Spectrum): a working ESP32-S3 implementation, with the frame layout in its `docs/protocol.md` and oscilloscope traces of every ACC line in `docs/scope-traces.md`. Port from that work rather than re-deriving it, and credit it. Licences: firmware and viewer GPL-3.0; the .NET `YaesuAccScope` library (NuGet) LGPL-3.0. ShackCat is GPL-3.0 (see `LICENSE`; `ShackCat.Spectrum` and `ShackCat.Audio` are the exceptions), so porting that code is allowed: keep the original copyright notices and name the source file in the header of anything ported.

## Rules

- **C#: explicit types, never `var`.** `.editorconfig` enforces this as a build warning; don't suppress it.
- **All paths relative** to the repo or the file that uses them. Never commit an absolute or drive-letter path.
- **Machine-specific settings only via environment variables** (SDK/toolchain locations, serial ports, audio devices, network ports). Document every new variable in the README's "Environment variables" section and add it to `tools/env.example.ps1` / `tools/env.example.sh`. Pi runtime settings are read in `host/src/ShackCat.Server/ServerSettings.cs`.
- Main development happens on the **shack PC** (Windows, connected to the radio); the laptop has a different disk layout. Don't assume either machine's folders.
- Don't push; Martin pushes to GitHub himself.

## Build

```
dotnet build host/ShackCat.slnx
dotnet publish host/src/ShackCat.Server -c Release -r linux-arm64 --self-contained false
```

Firmware (needs `PICO_SDK_PATH`), from `firmware/pico2w`:

```
cmake -S . -B build                  # or -DPICO_BOARD=pico, in build-pico
cmake --build build
```
