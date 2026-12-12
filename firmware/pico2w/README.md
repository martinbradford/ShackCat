# Pico 2W firmware

Low-level interface to the spectrum data on the FTdx101D ACC socket. Captures the stream and forwards it to the Pi 4B.

Language: C/C++ with the Raspberry Pi Pico SDK. Board: `pico2_w`.

## Building (Windows)

Set `PICO_SDK_PATH` (and `PICO_TOOLCHAIN_PATH` if the Arm toolchain isn't on `PATH`) for this machine, as described in the root README, then run from this folder:

```
cmake -S . -B build -DPICO_BOARD=pico2_w
cmake --build build
```

Copy `build/scu_lan101_pico.uf2` to the Pico in BOOTSEL mode.

## Open questions

- Electrical level and signalling of the ACC spectrum output (see `docs/acc-spectrum-interface.md`).
- Link to the Pi 4B: USB CDC, UART or Wi-Fi.
