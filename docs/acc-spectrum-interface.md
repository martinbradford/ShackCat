# ACC spectrum interface

Status: porting from prior work.

## Sources

- **Yaesu_ACC_Spectrum** by Colin MM5AGM: https://github.com/mm5agm/Yaesu_ACC_Spectrum
  - ESP32-S3 firmware that reads every scope frame from the ACC socket and sends it to a PC over USB.
  - Frame layout: `docs/protocol.md` in that repo (includes FTDX10 differences, contributed by Eugene YO9VA).
  - Oscilloscope traces of each ACC line: `docs/scope-traces.md`.
  - Hardware and wiring: `docs/setup-guide.md`.
  - `YaesuAccScope` .NET library (NuGet) for reading the board from a PC, with `ScopeRefiner` trace smoothing.

## Key facts (from the above, to be confirmed on our FTdx101D)

- Tested on the FTdx101MP and FTDX10; the FTdx101D is expected to behave like the MP but is unconfirmed.
- ACC lines are 3.3 V logic on the FTdx101MP, so the Pico 2W should connect without level shifting (check on the 101D).
- Frames carry Main and Sub spectrum, both VFOs, span, placement and the audio scope, at the radio's full 25 frames per second.

## Licensing

| Part of mm5agm's repo | Licence | What it means for SCU-LAN101 |
|---|---|---|
| Firmware, viewer, docs | GPL-3.0 | Facts about the protocol (frame layout, timings, pinout) can be used freely. Copying or translating its code into our firmware makes our firmware a derivative work, which must be released under GPL-3.0 if distributed, with source. |
| `YaesuAccScope` library | LGPL-3.0 | Our .NET server can reference it from NuGet without becoming GPL. Changes to the library itself must be shared under LGPL. |

SCU-LAN101 is GPL-3.0, so code from mm5agm's firmware can be ported directly. Keep his copyright notices on anything ported and credit the source in the file header.

## Porting plan

The detailed design is in [pico-capture-design.md](pico-capture-design.md).


1. Read the frame layout and scope traces; record anything 101D-specific here.
2. Re-implement the ESP32 capture on the RP2350 using PIO + DMA.
3. Decide whether the Pico's output to the Pi mimics the ESP32 board's USB format, which would let the server reuse `YaesuAccScope`.

## Open questions

- FTdx101D confirmation (Colin would like to hear results).
- Pico to Pi 4B link and framing.
