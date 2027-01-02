# ShackCat

ShackCat puts a Yaesu FTdx101D on your network. It is a homebrew alternative to Yaesu's SCU-LAN10, built from a Raspberry Pi 4B and, for the spectrum, a Raspberry Pi Pico 2W. You can listen, tune, see the band and transmit from a Windows PC elsewhere in the house, or away from home over a VPN, and use programs such as WSJT-X as if the radio were beside you.

> **ShackCat is still under development**, and will be for some weeks yet. It is in regular use at one station, but there are no ready-made downloads: you build it from the source. Expect things to change, and please try transmitting [into a dummy load first](#transmitting-dummy-load-first).

![The ShackCat client's spectrum window, showing part of 40 m with its waterfall and the received audio](docs/images/client-spectrum.png)

## What works today

| Feature | State |
|---|---|
| Receive and transmit audio over the network | Working. Used on the air for FT8 and WSPR |
| CAT control, for several programs at once | Working |
| Live spectrum and waterfall from both receivers | Working, with the Pico on a board that sits on the Pi's GPIO header, or over USB. The finished cable and case are still to be made |
| Windows client | Working: audio, spectrum, click-to-tune, band and mode, saved profiles |
| Web dashboard: status, transmit lock, radio on and off | Working |
| Remote use over a VPN | Working. Used from a boat over 5G |
| Yaesu's own SCU-LAN10 software | **Doesn't work with ShackCat.** Its protocol isn't supported |
| Voice and CW | Not proven on the air. ShackCat can't send Morse yet |

**Radios:** it has been tested only on an FTdx101D. The FTdx101MP sends its spectrum in the same form, but nobody has tried ShackCat on one. Other radios aren't supported. **ShackCat refuses to transmit with any radio but an FTdx101D**, because its [transmit checks](docs/transmit.md#other-radios) haven't been tried on any other. If you have one of these and would like to try, there is a page for each:

- **[FTDX10](docs/ftdx10.md):** receiving should need few changes. Transmitting isn't ready.
- **[FT-710](docs/ft-710.md):** looks possible, without a Pico, but needs new code.

## What you need

- A Yaesu FTdx101D
- A Raspberry Pi 4B with 64-bit Raspberry Pi OS, on a wired network connection if possible. If you can't use a cable, [try your Wi-Fi](docs/wifi.md) before you buy the rest. The software was developed on a 4GB model, it will probably run on the cheaper 2GB version, but this has not been tested
- A USB cable from the radio to the Pi, which carries CAT and audio
- A Windows PC with the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), for the client
- A dummy load, for the first transmissions
- **For the spectrum only:** a Raspberry Pi Pico 2 or 2W and a cable you make for the radio's ACC socket

Audio, CAT and the dashboard work without the Pico, so you can start with just the Pi and a USB cable.

> **Take care with the ACC socket.** Its pin 8 carries 13.8 V, and a short to a signal pin could damage the radio. Follow the [wiring and checks](docs/ShackCat-ACC-Pinout.md) exactly.

## Getting started

1. **Set up the Pi** by following [docs/pi-setup.md](docs/pi-setup.md). It ends with the server running and its dashboard at `http://<Pi address>:8080`.
2. **Start the client** on the Windows PC: clone or download this repository and double-click `tools/run-client.cmd`, which builds the client and starts it.
3. In the client, enter the **Pi address**, such as `192.168.1.50:8080`, choose your speakers in **Play through**, and press **Start audio**. You should hear the radio.
4. **Add the spectrum** when you're ready: [build and load the Pico's firmware](firmware/pico2w/README.md), wire it to the radio, then press **Spectrum** in the client.

![The ShackCat client's main window](docs/images/client.png)

### If the client can't connect but the dashboard opens

If the client says "Unable to connect to the remote server" or "No status from the Pi", while the dashboard opens in a browser on the same PC, a VPN or security program on that PC may be the cause. We have seen this with Norton VPN turned on. Windows refused the kind of network connection that .NET programs such as the client and 101Cats normally open, a combined IPv6 and IPv4 one, even though the Pi's address was an IPv4 one. Browsers can still get through.

Try either of these:

- **Turn the VPN off**, unless it is the one you need to reach the Pi.
- **Tell .NET to use IPv4 only.** This cured it. In PowerShell:

  ```powershell
  [Environment]::SetEnvironmentVariable('DOTNET_SYSTEM_NET_DISABLEIPV6', '1', 'User')
  ```

  Then close the client and 101Cats, and the terminal or Visual Studio you start them from, and start them again. The setting applies to all .NET programs that you run under your Windows account. To undo it, run the same line with `$null` in place of `'1'`.

## Using WSJT-X and other programs

The other program needs two things: the radio's sound, which the ShackCat client carries, and control of the radio (CAT), which comes from the Pi.

```
radio's sound     Pi ──► ShackCat client ──► virtual cable 1 ──► WSJT-X
transmit sound    WSJT-X ──► virtual cable 2 ──► ShackCat client ──► Pi
control (CAT)     WSJT-X ◄──► Pi, over the network or through the client's COM port
```

### Sound

You need two virtual audio cables, such as those from [VB-Audio](https://vb-audio.com/Cable/), or Voicemeeter. A virtual cable has two ends: what one program plays into its *Input*, another records from its *Output*.

| Set this | To |
|---|---|
| Client: **Play through** | Input of cable 1 |
| WSJT-X: Settings, Audio, Input | Output of cable 1 |
| WSJT-X: Settings, Audio, Output | Input of cable 2 |
| Client: **Send from** | Output of cable 2 |

Press **Start audio**. WSJT-X should now decode. Leave **Send transmit audio** unticked until you want to transmit.

### Control

There are three ways to connect. WSJT-X needs only the first.

| Way | For | Settings |
|---|---|---|
| **Hamlib, over the network** | WSJT-X, and other programs that offer "Hamlib NET rigctl" | Rig **Hamlib NET rigctl**, network server `<Pi address>:4532` |
| **Yaesu CAT through a COM port** | Programs that expect a radio on a COM port | Make a pair of virtual COM ports with a separate driver. Choose one as the client's **CAT COM port**. In the program, choose the **FTdx101D** and the other port. Keep the client open |
| **Yaesu CAT over the network** | Programs that can send CAT over TCP | `<Pi address>:4534` |

In WSJT-X's **Radio** settings, also choose PTT Method **CAT**, Mode **Data/Pkt** and Split Operation **None**. In any program, use CAT for PTT, never RTS or DTR.

[docs/cat.md](docs/cat.md) has the details, including virtual COM port drivers and the few commands that ShackCat refuses.

### 101Cats

101Cats, a control program for the FTdx101D, will work with ShackCat directly from Version 2, which is due quite soon. It has its own spectrum window and carries the audio itself, so it won't need the ShackCat client.

## Transmitting: dummy load first

Until you have seen it key and release reliably at your station, use a dummy load and low power, and stay where you can see the radio.

1. Set the radio's own **transmit time-out timer**. It is the last protection if the Pi itself fails.
2. Check that the radio takes its transmit audio from **USB** in the mode you use: see [the menu settings](docs/transmit.md#modes).
3. Connect the dummy load.
4. [Set the dashboard's password](docs/dashboard.md#setting-it-up), then unlock transmit there. It locks again whenever the server restarts, unless you change that.
5. In the client, tick **Send transmit audio**. ShackCat transmits only while the computer that keys the radio is also sending it audio. Several computers can listen at once, but tick this on **only one**: ShackCat takes transmit audio from one at a time and refuses the others.
6. Press **Tune** in WSJT-X, then press it again to stop. Turn WSJT-X's **Pwr** slider down until the radio's ALC barely moves.

![The dashboard, with the radio's status and the transmit controls](docs/images/dashboard.png)

As installed, ShackCat limits transmissions to 5 W and 20 seconds. It also stops transmitting if the audio stops, the controlling program disconnects or the radio stops answering. **Stop transmitting**, in the client and on the dashboard, works at any time. All the rules are in [docs/transmit.md](docs/transmit.md).

## Keep it off the internet

**Please protect your self and your network** ShackCat has not been security hardened and should not be directly accessible from any network that is not under your control. A hostile application gaining access to your ShackCat box could then piggy-back through it onto your entire LAN!

**Audio and CAT have no login**, so anyone who can reach the Pi can listen and tune, and can transmit while transmit is unlocked. Never forward its ports on your router. To use it away from home, connect through a VPN.

## How it fits together

```
FTdx101D ──ACC (spectrum)──► Pico 2W ──(USB or GPIO header)──┐
FTdx101D ──USB (CAT + audio)───────────────────────────────►  Pi 4B ──LAN──► Clients
```

| Component | Folder | Platform | Language |
|-----------|--------|----------|----------|
| Spectrum interface | `firmware/pico2w` | Raspberry Pi Pico 2W (RP2350) | C/C++, Pico SDK |
| Network server | `host` | Raspberry Pi 4B, Linux ARM64 | C# / .NET 10 |
| Protocol and hardware notes | `docs` | | Markdown |

See [docs/ROADMAP.md](docs/ROADMAP.md) for progress, [docs/lessons-learned.md](docs/lessons-learned.md) for what we have found out, and [CLAUDE.md](CLAUDE.md) for the standing rules used when working with Claude.

## Repository layout

```
firmware/pico2w/        Pico 2W firmware (CMake, Pico SDK)
host/                   .NET solution for the Pi 4B
  ShackCat.slnx
  src/ShackCat.Audio     Audio library that other C# programs can use (BSD licence)
  src/ShackCat.Protocol  SCU-LAN10-compatible protocol library
  src/ShackCat.Client    Windows audio client
  src/ShackCat.Spectrum  Spectrum library that other C# programs can use (BSD licence)
  src/ShackCat.Server    Server app: merges spectrum, CAT and audio, serves clients
  tests/ShackCat.Server.Tests  Unit tests for the server (dotnet test)
third_party/tapo-csharp Git submodule: TapoCSharp, for the PSU's Tapo smart socket
docs/                   Protocol, ACC spectrum, CAT and audio notes; ROADMAP.md
tools/                  Helper scripts (capture, deploy) as they appear
```

## Building

**Host (from Windows):**

```
dotnet build host/ShackCat.slnx
dotnet publish host/src/ShackCat.Server -c Release -r linux-arm64 --self-contained false
```

**Server (on the Pi):** install it with `tools/install-server.sh`, then open the dashboard at `http://<Pi address>:8080` in a browser on the LAN. See [docs/dashboard.md](docs/dashboard.md). The dashboard can also switch the radio's power supply, but only through a TP-Link Tapo smart socket: see [docs/psu-power-control.md](docs/psu-power-control.md).

After cloning, fetch the submodule (TapoCSharp) with `git submodule update --init`; `tools/install-server.sh` does this itself.

**Audio client (on Windows):** `tools/run-client.cmd` builds and starts `ShackCat.Client`. Its four profile buttons keep the settings for different places: see [docs/client-profiles.md](docs/client-profiles.md).

**Firmware:** see [firmware/pico2w/README.md](firmware/pico2w/README.md).

## Environment variables

All paths in the repository are relative. Anything that differs between machines (the laptop, the shack PC, the Pi 4B) comes from environment variables, so nothing machine-specific is committed. Templates: [tools/env.example.ps1](tools/env.example.ps1) (Windows) and [tools/env.example.sh](tools/env.example.sh) (Pi). Copy one to `tools/env.local.ps1` / `tools/env.local.sh` (git-ignored), fill it in, and dot-source it, or set the variables permanently in the system settings.

**Development PC (firmware build)**

| Variable | Required | Meaning |
|----------|----------|---------|
| `PICO_SDK_PATH` | Yes | Root of the Pico SDK checkout |
| `PICO_TOOLCHAIN_PATH` | No | Arm GNU toolchain folder, if `arm-none-eabi-gcc` isn't on `PATH` |
| `PICO_BOARD` | No | `pico2_w` (default), `pico2` for a plain Pico 2, or `pico` / `pico_w` for a Pico 1 (RP2040) on the bench |

**Pi 4B (server runtime)**: read by `ShackCat.Server` at startup.

| Variable | Default | Meaning |
|----------|---------|---------|
| `SHACKCAT_CAT_PORT` | (none) | Serial device for CAT, e.g. `/dev/ttyUSB0` |
| `SHACKCAT_CAT_BAUD` | `38400` | CAT baud rate |
| `SHACKCAT_CAT_POLLING` | `0` | `1` asks the radio for its status several times a second, even when nothing changes. Otherwise the server relies on the radio's own reports, so that the radio's screen saver can start |
| `SHACKCAT_AUDIO_DEVICE` | (none) | ALSA device for the radio's USB audio, e.g. `hw:1,0` |
| `SHACKCAT_PICO_PORT` | (none) | Serial device for the Pico 2W link. Best its name under `/dev/serial/by-id/`. See [docs/spectrum.md](docs/spectrum.md) |
| `SHACKCAT_PICO_LINK` | `usb` | `serial` if the Pico is on the Pi's GPIO header instead of USB. See [docs/pico-board-wiring.md](docs/pico-board-wiring.md) |
| `SHACKCAT_LISTEN_PORT` | `0` (unset) | TCP port clients connect to; to be fixed once the SCU-LAN10 protocol is documented |
| `SHACKCAT_WEB_PORT` | `8080` | Port of the dashboard and the audio. The enhanced audio link uses the same number over UDP |
| `SHACKCAT_RIGCTL_PORT` | `4532` | Port for CAT clients using Hamlib's network protocol, e.g. WSJT-X with the rig "Hamlib NET rigctl" |
| `SHACKCAT_RAW_CAT_PORT` | `4534` | Port for raw Yaesu CAT. The Windows client uses the same variable. See [docs/cat.md](docs/cat.md) |
| `SHACKCAT_DATA_FOLDER` | `~/.local/share/shackcat` | Where the server keeps the dashboard's password |
| `SHACKCAT_TX_ENABLE` | (locked) | `1` starts with transmit unlocked. Anything else starts locked. The dashboard can change it while the server runs. Read [docs/transmit.md](docs/transmit.md) first |
| `SHACKCAT_TX_MAX_WATTS` | `5` | Highest power setting allowed while transmitting, 5 to 100. The radio's setting is lowered to this before keying |
| `SHACKCAT_TX_MAX_SECONDS` | `20` | Longest single transmission, 1 to 300. FT8 needs about 13 |
| `SHACKCAT_TX_LONG_SECONDS` | `180` | Longest single transmission while **Allow long transmissions** is on in the dashboard, 1 to 300. WSPR needs about 115 |
| `SHACKCAT_TX_AUDIO_DEVICE` | same as `SHACKCAT_AUDIO_DEVICE` | ALSA device that transmit audio is played into |
| `SHACKCAT_TAPO_USER` | (none) | Tapo account e-mail, for switching the radio's PSU. **TP-Link Tapo smart sockets only.** Keep all four Tapo settings in `~/.config/shackcat/tapo.env` (mode 600), not in the repository. See [docs/psu-power-control.md](docs/psu-power-control.md) |
| `SHACKCAT_TAPO_PASSWORD` | (none) | Tapo account password |
| `SHACKCAT_TAPO_HOST` | (none) | IP address of the Tapo strip, e.g. a P304M |
| `SHACKCAT_TAPO_SOCKET` | (none) | Name of the strip's socket that feeds the PSU, as set in the Tapo app. Without all four, PSU control is off |

**Windows PC (audio client)**: read by `ShackCat.Client`. Its window saves them for you as Windows user variables, so there's normally no need to set them by hand.

| Variable | Default | Meaning |
|----------|---------|---------|
| `SHACKCAT_SERVER` | (none) | Address and web port of the Pi, e.g. `<Pi address>:8080` |
| `SHACKCAT_OUTPUT_DEVICE` | Windows default | Name of the sound output to play through |
| `SHACKCAT_RX_CHANNEL` | `left` | Receive channel to play: `left`, `right` or `both`. Set by the client's **Channel** box |
| `SHACKCAT_RAW_CAT_PORT` | `4534` | The Pi's port for raw Yaesu CAT. It has no box in the window |
| `SHACKCAT_BUFFER_MS` | `60` | Audio held ready to cover pauses, 20 to 500 ms. Used for transmit audio too |
| `SHACKCAT_AUDIO_LINK` | `tcp` | How the client carries audio: `tcp` for the original link or `udp` for the enhanced one. Set by the client's **Audio link** box |
| `SHACKCAT_REPEAT_MS` | `80` | Over UDP, how far behind each block of received audio its repeat comes, 20 to 200 ms, but at most half the buffer. Set by the client's **Repeat** box |
| `SHACKCAT_RX_FORMAT` | `full` | Receive audio on the network: `full` (48 kHz) or `narrow` (12 kHz, about a third of the traffic). Set by the client's **Receive quality** box |
| `SHACKCAT_TX_FORMAT` | `full` | The same for transmit audio. Set by the client's **Send quality** box |
| `SHACKCAT_TX_SKIP_SILENCE` | `1` | `1` sends transmit audio only while there is sound. `0` sends it all the time |
| `SHACKCAT_BUFFER_SILENCE_MS` | `500` | Silence the automatic buffer may allow in 10 minutes, in milliseconds, from 0 to 10000. More gives a smaller buffer |
| `SHACKCAT_BUFFER_MIN_MS` | `40` | The automatic buffer never goes below this, 40 to 500 ms. Set by the client's **Minimum** box |
| `SHACKCAT_BUFFER_AUTO` | `1` | `1` lets the buffer choose its own size, starting from `SHACKCAT_BUFFER_MS`. `0` keeps that size |
| `SHACKCAT_SPECTRUM_RECEIVER` | `main` | Receivers in the client's **Spectrum** window: `main`, `sub` or `both` |
| `SHACKCAT_SPECTRUM_EVERY` | `1` | `1` for all 25 rows a second, `2` for every other one, up to `25`. Set by **Rows a second** |
| `SHACKCAT_SPECTRUM_AUTO` | `1` | `1` follows the noise floor. `0` uses `SHACKCAT_SPECTRUM_FLOOR` |
| `SHACKCAT_SPECTRUM_FLOOR` | `60` | Level at the bottom of the picture, 0 to 220 |
| `SHACKCAT_SPECTRUM_RANGE` | `120` | Levels shown above the bottom, 20 to 250 |
| `SHACKCAT_SPECTRUM_SMOOTH` | `1` | `1` averages the trace over the last few rows |
| `SHACKCAT_SPECTRUM_AUDIO` | `0` | `1` also shows the audio spectrum. Set by **Audio** in the **Spectrum** window |
| `SHACKCAT_CAT_COM_PORT` | (none) | The client's end of a pair of virtual COM ports |
| `SHACKCAT_TX_INPUT_DEVICE` | (none) | Name of the sound input to send as transmit audio, normally a virtual cable |

## Coding conventions

- C#: explicit types, never `var` (enforced as a build warning by `.editorconfig`).
- Line endings: LF in the repo except Windows-only files (see `.gitattributes`).

## Licence

ShackCat is free software under the GNU General Public License v3.0; see [LICENSE](LICENSE). This matches the licence of the ESP32 firmware it builds on. The Pico firmware files that hold code from it are under version 3 only. The spectrum and audio libraries, `host/src/ShackCat.Spectrum` and `host/src/ShackCat.Audio`, are instead under the [BSD 3-Clause licence](host/src/ShackCat.Spectrum/LICENSE), so that other programs can include them.

## Acknowledgements

- **Colin MM5AGM** for [Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum), which decoded the scope data on the ACC socket and built a working ESP32-S3 interface. The Pico 2W firmware here builds on that work, and the server, web page and Windows client can show the spectrum only because of it. Its firmware is GPL-3.0 and its `YaesuAccScope` library LGPL-3.0; see [docs/acc-spectrum-interface.md](docs/acc-spectrum-interface.md#licensing).
- **Eugene YO9VA** for the FTDX10 support in that project.
- **The people whose earlier work on the FTDX10 and FT-710 Colin built on**: SLTPLAN, sanjint.com, ratmandu and CarrierWaveApp. His [credits](https://github.com/mm5agm/Yaesu_ACC_Spectrum#credits-and-background) say what each of them found.
- **Martin Alderson** for [TapoCSharp](https://github.com/martinbradford/tapo-csharp) (MIT), used to switch the PSU's Tapo smart socket, and **Mihai Dinculescu** for the Rust [tapo](https://github.com/mihai-dinculescu/tapo) crate (MIT) that it follows. See [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
