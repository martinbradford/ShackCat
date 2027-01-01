# Pico 2W firmware

N.B. I used a Pico 2W for development, but the W is not really needed. The USB port of the Pico is taken over as the data path between the two boards and I decided to buy the W version in order to give me an alternative channel for debugging and logging. In practice, this has not proved necessary and the cheaper Pico 2 can be used. The even cheaper Pico 1 will almost certainly work too, but has not been tested.

Low-level interface to the spectrum data on the FTdx101D ACC socket. Captures the stream and forwards it to the Pi 4B.

Language: C/C++ with the Raspberry Pi Pico SDK.

Boards: `pico2_w` (Pico 2W, RP2350, the default), `pico2` (plain Pico 2, for the finished unit), and `pico` or `pico_w` (Pico 1, RP2040, for bench work). Choose with the `PICO_BOARD` environment variable, or `-DPICO_BOARD=...` on the CMake command line. Use a separate build folder per board (CMake caches the board).

## Building (Windows)

Set `PICO_SDK_PATH` (and `PICO_TOOLCHAIN_PATH` if the Arm toolchain isn't on `PATH`) for this machine, as described in the root README, then run from this folder:

```
cmake -S . -B build              # board from PICO_BOARD, default pico2_w
cmake --build build

cmake -S . -B build-pico -DPICO_BOARD=pico   # Pico 1
cmake --build build-pico
```

Copy `build/shackcat_pico.uf2` to the Pico in BOOTSEL mode.

On Linux the same commands work, with `cmake`, `arm-none-eabi-gcc` (with newlib and libstdc++) and the Pico SDK installed. `picotool load -f -v -x build/shackcat_pico.uf2` flashes a Pico that is already running this firmware, without the BOOTSEL button.

## The two firmwares

| File | Use |
|---|---|
| `shackcat_pico.uf2` | The firmware: captures the radio's scope frames and sends them over USB, or over the serial link while the Pi's server is heard there ([wiring](../../docs/pico-board-wiring.md)) |
| `shackcat_selftest.uf2` | The same capture, fed by a simulated radio inside the Pico. **It drives the ACC pins (GP3, GP5, GP7, GP9, GP21): never run it on a Pico wired to the radio** |

Check either from the Pi, from the repository root (the port is `SHACKCAT_PICO_PORT`, or `/dev/ttyACM0`):

```
python3 tools/check_pico_capture.py                   # frames, gaps, status text
python3 tools/check_pico_capture.py --self-test       # and every byte, with the self-test firmware
```

Add `--serial` for the serial link.

The LED is steady with no frames, and changes once a second while they arrive.

The design is in [docs/pico-capture-design.md](../../docs/pico-capture-design.md). The packet format, commands and status text are ported from Colin MM5AGM's [Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum) (GPL-3.0).

Confirmed on our FTdx101D on 2026-12-24. The wiring is in [docs/ShackCat-ACC-Pinout.md](../../docs/ShackCat-ACC-Pinout.md).
