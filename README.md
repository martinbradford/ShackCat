# SCU-LAN101

A home-grown replacement for the Yaesu SCU-LAN10 network interface, built for the FTdx101D.

## Architecture

```
FTdx101D ──ACC (spectrum)──► Pico 2W ──(USB/UART/Wi-Fi TBD)──┐
FTdx101D ──USB (CAT + audio)───────────────────────────────►  Pi 4B ──LAN──► Clients (e.g. 101Cats)
```

| Component | Folder | Platform | Language |
|-----------|--------|----------|----------|
| Spectrum interface | `firmware/pico2w` | Raspberry Pi Pico 2W (RP2350) | C/C++, Pico SDK |
| Network server | `host` | Raspberry Pi 4B, Linux ARM64 | C# / .NET 10 |
| Protocol and hardware notes | `docs` | | Markdown |

## Repository layout

```
firmware/pico2w/        Pico 2W firmware (CMake, Pico SDK)
host/                   .NET solution for the Pi 4B
  ScuLan101.slnx
  src/ScuLan101.Protocol  SCU-LAN10-compatible protocol library
  src/ScuLan101.Server    Server app: merges spectrum, CAT and audio, serves clients
docs/                   Protocol, ACC spectrum, CAT and audio notes
tools/                  Helper scripts (capture, deploy) as they appear
```

## Building

**Host (from Windows):**

```
dotnet build host/ScuLan101.slnx
dotnet publish host/src/ScuLan101.Server -c Release -r linux-arm64 --self-contained false
```

**Firmware:** see [firmware/pico2w/README.md](firmware/pico2w/README.md).

## Coding conventions

- C#: explicit types, never `var` (enforced as a build warning by `.editorconfig`).
- Line endings: LF in the repo except Windows-only files (see `.gitattributes`).
