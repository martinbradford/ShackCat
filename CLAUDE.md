# CLAUDE.md

Standing rules for Claude when working in this repository. Progress lives in [docs/ROADMAP.md](docs/ROADMAP.md); update it when a step is finished.

## Project

SCU-LAN101: a home-grown replacement for the Yaesu SCU-LAN10 network interface for the FTdx101D.
- `firmware/pico2w`: Pico 2W firmware, **C/C++ with the Pico SDK** (CMake; board from `PICO_BOARD`: `pico2_w` default, `pico` for a Pico 1 on the bench). Keep the capture path to APIs common to RP2040 and RP2350; CYW43/Wi-Fi code must be conditional. Captures spectrum data from the radio's ACC socket and forwards it to the Pi 4B.
- `host`: Pi 4B software, **C# / .NET 10**, solution `host/ScuLan101.slnx`.
  - `ScuLan101.Protocol`: SCU-LAN10 protocol library. Keep it **free of I/O** (no sockets, serial, audio, files) so it can be unit-tested on Windows.
  - `ScuLan101.Server`: the executable; owns all hardware and network I/O.
  - `ScuLan101.Client`: Windows audio client (WinForms). Keep `AudioReceiver` and `AudioSender` free of Windows-only code so they can be tested on the Pi.
- `docs`: protocol, ACC spectrum, CAT and audio notes; `ROADMAP.md` tracks progress.
- `tools`: helper scripts and env templates.
- `third_party/tapo-csharp`: git submodule (TapoCSharp, MIT) for the PSU's Tapo smart socket. Leave its code as it is; changes belong in its own repository. Our style rules are switched off for `third_party`.

## Prior work: ACC spectrum decoding

The primary source for the ACC spectrum interface is Colin MM5AGM's **Yaesu_ACC_Spectrum** (https://github.com/mm5agm/Yaesu_ACC_Spectrum): a working ESP32-S3 implementation, with the frame layout in its `docs/protocol.md` and oscilloscope traces of every ACC line in `docs/scope-traces.md`. Port from that work rather than re-deriving it, and credit it. Licences: firmware and viewer GPL-3.0; the .NET `YaesuAccScope` library (NuGet) LGPL-3.0. SCU-LAN101 is GPL-3.0 (see `LICENSE`), so porting that code is allowed: keep the original copyright notices and name the source file in the header of anything ported.

## Rules

- **C#: explicit types, never `var`.** `.editorconfig` enforces this as a build warning; don't suppress it.
- **All paths relative** to the repo or the file that uses them. Never commit an absolute or drive-letter path.
- **Machine-specific settings only via environment variables** (SDK/toolchain locations, serial ports, audio devices, network ports). Document every new variable in the README's "Environment variables" section and add it to `tools/env.example.ps1` / `tools/env.example.sh`. Pi runtime settings are read in `host/src/ScuLan101.Server/ServerSettings.cs`.
- Main development happens on the **shack PC** (Windows, connected to the radio); the laptop has a different disk layout. Don't assume either machine's folders.
- Don't push; Martin pushes to GitHub himself.

## Build

```
dotnet build host/ScuLan101.slnx
dotnet publish host/src/ScuLan101.Server -c Release -r linux-arm64 --self-contained false
```

Firmware (needs `PICO_SDK_PATH`), from `firmware/pico2w`:

```
cmake -S . -B build                  # or -DPICO_BOARD=pico, in build-pico
cmake --build build
```
