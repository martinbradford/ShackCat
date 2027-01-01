# ACC spectrum interface

Status: working on our FTdx101D since 2026-12-24, first on a breadboard and since 2026-12-31 on a [board of its own](pico-board-wiring.md). The cable is described in [ShackCat-ACC-Pinout.md](ShackCat-ACC-Pinout.md).

## Sources

- **Yaesu_ACC_Spectrum** by Colin MM5AGM: https://github.com/mm5agm/Yaesu_ACC_Spectrum
  - ESP32-S3 firmware that reads every scope frame from the ACC socket and sends it to a PC over USB.
  - Frame layout: `docs/protocol.md` in that repo (includes FTDX10 differences, contributed by Eugene YO9VA).
  - Oscilloscope traces of each ACC line: `docs/scope-traces.md`.
  - Hardware and wiring: `docs/setup-guide.md`.
  - `YaesuAccScope` .NET library (NuGet) for reading the board from a PC, with `ScopeRefiner` trace smoothing.

## Key facts (from the above)

- Tested by Colin on the FTdx101MP and FTDX10. **The FTdx101D behaves like the MP**: see below.
- ACC lines are 3.3 V logic, so the Pico 2W connects without level shifting.
- Frames carry Main and Sub spectrum, both VFOs, span, placement and the audio scope, at the radio's full 25 frames per second.

## Confirmed on our FTdx101D (2026-12-24)

- Martin checked the ACC signals with an oscilloscope. All of them matched Colin's documentation.
- The Pico 2W then captured the radio live: 25 rows a second from Main and from Sub, frequencies that match CAT, and a picture that matches the radio's own scope. The frame layout is therefore the MP's.
- A run of 70 minutes, 15:05 to 16:15, gave 105,009 rows from each receiver, with none missing or malformed. The Pico's counts of rows lost and not sent never moved.

During that run the Pi also carried audio with no overruns, and CAT answered in about 6 ms. The whole Pi stayed under 10% load and reached 29 °C at most, with no throttling. The server used about 16% of one core, and about 34% once the laptop's client joined at 15:41.

## Licensing

| Part of mm5agm's repo | Licence | What it means for ShackCat |
|---|---|---|
| Firmware, viewer, docs | GPL-3.0 | Facts about the protocol (frame layout, timings, pinout) can be used freely. Copying or translating its code into our firmware makes our firmware a derivative work, which must be released under GPL-3.0 if distributed, with source. |
| `YaesuAccScope` library | LGPL-3.0 | Our .NET server can reference it from NuGet without becoming GPL. Changes to the library itself must be shared under LGPL. |

ShackCat is GPL-3.0, so code from mm5agm's firmware can be ported directly. Keep his copyright notices on anything ported and credit the source in the file header.

## Porting plan

The detailed design is in [pico-capture-design.md](pico-capture-design.md).


1. Read the frame layout and scope traces; record anything 101D-specific here.
2. Re-implement the ESP32 capture on the RP2350 using PIO + DMA.
3. Decide whether the Pico's output to the Pi mimics the ESP32 board's USB format, which would let the server reuse `YaesuAccScope`.

## Open questions

- Colin would like to hear that the FTdx101D works. Not reported to him yet, as far as this repository records.
