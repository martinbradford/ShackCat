# Pico 2W firmware

Low-level interface to the spectrum data on the FTdx101D ACC socket. Captures the stream and forwards it to the Pi 4B.

Language: C/C++ with the Raspberry Pi Pico SDK.

Boards: `pico2_w` (Pico 2W, RP2350, the target and the default) and `pico` (Pico 1, RP2040, for bench work until a Pico 2W arrives). Choose with the `PICO_BOARD` environment variable, or `-DPICO_BOARD=...` on the CMake command line. Use a separate build folder per board (CMake caches the board).

## Building (Windows)

Set `PICO_SDK_PATH` (and `PICO_TOOLCHAIN_PATH` if the Arm toolchain isn't on `PATH`) for this machine, as described in the root README, then run from this folder:

```
cmake -S . -B build              # board from PICO_BOARD, default pico2_w
cmake --build build

cmake -S . -B build-pico -DPICO_BOARD=pico   # Pico 1
cmake --build build-pico
```

Copy `build/scu_lan101_pico.uf2` to the Pico in BOOTSEL mode.

## Open questions

- Electrical level and signalling of the ACC spectrum output (see `docs/acc-spectrum-interface.md`).
- Link to the Pi 4B: USB CDC, UART or Wi-Fi.
