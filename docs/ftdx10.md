# Using ShackCat with an FTDX10

**Nobody has tried ShackCat on an FTDX10 yet, but receiving should need few changes.** The FTDX10 sends its spectrum out of the same ACC socket as the FTdx101D, in nearly the same form, and speaks nearly the same CAT. Transmitting needs more work, because its menu numbers are different.

If you have one and would like to try, please [tell us how it goes](https://github.com/martinbradford/ShackCat/issues), whether it works or not. Martin, who wrote ShackCat, has only an FTdx101D.

> **Keep transmit locked.** ShackCat's transmit checks are written for the FTdx101D's menu, and don't protect an FTDX10. Leave the dashboard's transmit lock on, and leave `SHACKCAT_TX_ENABLE` unset. See [Transmit](#transmit).

## What to expect

| Part | On an FTDX10 | How we know |
|---|---|---|
| Spectrum and waterfall | Should work, with one change for some radios ([below](#the-library-version)) | ShackCat's own code decoded recordings from two FTDX10s, 2026-12-28 |
| Wiring to the ACC socket | The same as the FTdx101D | Eugene YO9VA uses Colin MM5AGM's board, with the same connections. The Pico hasn't been tried |
| Audio spectrum | Should work | The same recordings |
| CAT and receive audio over USB | Should work | Yaesu's manual lists the commands that ShackCat needs. Not tried |
| Sub receiver | There isn't one | Choose **Main** in the client and on the web page. **Sub** stays empty |
| Transmit | **Not ready** | The menu numbers differ |

## Trying it on receive

1. Set up the Pi, the server and the client as for an FTdx101D: see [Getting started](../README.md#getting-started). On the Pi, use only the serial port whose name contains `if00`.
2. Check the frequency on the dashboard and the sound in the client. Tune and change mode from the client and at the radio, and see that each follows the other.
3. For the spectrum, follow the [wiring and its checks](ShackCat-ACC-Pinout.md) exactly. **ACC pin 8 carries 13.8 V.** First check that your radio's own manual gives the same pins.
4. Choose **Main** in the client's **Spectrum** window. Compare it with the radio's screen, in Center, Cursor and Fix.

Only Yaesu's own firmware is likely to work. Modified firmware can send different frames.

### The library version

ShackCat reads the frames with Colin's `YaesuAccScope` library, version 0.4.1. Some FTDX10s send 8 more bytes than others, and 0.4.1 takes those radios for an FTdx101: the picture then has no frequencies, and an empty Sub appears. Version 0.4.2 cures it.

To change it, set the version of `YaesuAccScope` to `0.4.2` in `host/src/ShackCat.Server/ShackCat.Server.csproj`, and install the server again. We decoded 22 recordings with each version. With 0.4.1, the 21 from Eugene's radio were right and the one from SP3L's wasn't. With 0.4.2, all 22 were right.

## What is different

From Yaesu's FTDX10 CAT manual, and from Colin's notes. `ID;` gives `ID0761;`, where the FTdx101D gives `ID0681;`.

- **One receiver, two VFOs.** The spectrum frame has only the VFO in use. VFO B's frequency and mode can still be read and set by CAT (`FB`, `MD1`).
- **It doesn't answer questions about its scope** (`SS`), though it obeys the settings (measured by Eugene). ShackCat's server doesn't ask, but a program using its CAT port might wait for an answer.
- **The S-meter reports haven't been checked.** The server expects the radio to send `RM0` with six digits while it receives. If they don't come, the dashboard's meter won't move, and the server will keep sending `AI1;`, which may stop the screen saver ([cat.md](cat.md#leaving-the-radio-alone)).

## Transmit

Before it keys the radio, ShackCat reads the menu to make sure that the sound will come from the Pi and not from the microphone ([transmit.md](transmit.md#modes)). On an FTDX10 those settings have other numbers:

| Setting | FTdx101D, as in ShackCat | FTDX10 |
|---|---|---|
| SSB: MOD SOURCE, REAR SELECT | `010111`, `010112` | `010113`, `010114` |
| AM: MOD SOURCE, REAR SELECT | `010211`, `010213` | `010213`, `010215` |
| FM: MOD SOURCE, REAR SELECT | `010310`, `010312` | `010312`, `010314` |
| DATA: MOD SOURCE, REAR SELECT | `010413`, `010414` | `010415`, `010416` |
| RPTT SELECT: SSB, AM, FM, DATA | `010114`, `010215`, `010314`, `010416` | `010116`, `010217`, `010316`, `010418` |
| PC KEYING | `020115` | `020116` |
| CAT rate, time-out and RTS | `030111` to `030113` | `030108` to `030110` |
| **Transmit time-out timer** | `030118` | **`030116`** |

The values are the same: MOD SOURCE must be 1 (REAR), and REAR SELECT must be 1 (USB). The resets are in group 05 on both.

With the numbers as they are now, an FTDX10 would be refused in SSB, AM and DATA, and so in WSJT-X. In FM it could be keyed without a check that the sound comes from USB. CW, RTTY and PSK have no menu check on any radio. A program could also switch off the FTDX10's transmit time-out timer, which ShackCat doesn't let it do on an FTdx101D.

### For whoever adds it

This needs an FTDX10, its owner beside it, and a dummy load. Start with [CLAUDE.md](../CLAUDE.md) and [transmit.md](transmit.md). The [FT-710 guide](ft-710.md#for-claude-or-whoever-writes-the-code) has the rules for working with an AI assistant, and its [stage 4](ft-710.md#stage-4-transmit) has the steps for transmit. They apply here too, with the numbers above. In short:

1. Check every number in the table against the manual for your radio's firmware, and against the radio.
2. Choose the menu numbers by the radio's `ID`, in `WhyNotInMode` (`CatLink.cs`) and `_guardedMenus` (`CatCommand.cs`). Leave the FTdx101D's as they are.
3. Compare the list of commands in `CatCommand.cs` with the manual. Refuse any that aren't in it.
4. Check which VFO, and so which mode, it transmits on: with split, and with VFO B in use. `ReadTransmitModes` was written for a radio with two receivers. The manual gives `FT` other values for setting than for reading.
5. Teach the simulated radio in `host/tests/transmit` to be an FTDX10, and run all the transmit tests as both radios.
6. Then the dummy load: first that it refuses with MOD SOURCE on MIC, then that it always releases.

## Sources and credits

- **Eugene YO9VA**, who captured and decoded the FTDX10's frames on his own radio, and **SP3L**, whose radio showed the longer frames
- **Colin MM5AGM** for [Yaesu_ACC_Spectrum](https://github.com/mm5agm/Yaesu_ACC_Spectrum): [the FTDX10's frames](https://github.com/mm5agm/Yaesu_ACC_Spectrum/blob/main/docs/protocol.md#the-ftdx10), the recordings and the library. His [Yaesu Web Control](https://github.com/mm5agm/Yaesu_Web_Control) has a table of the FTDX10's menu
- Yaesu's *FTDX10 CAT Operation Reference Manual*. The audio source, RPTT, CAT rate and time-out timer numbers agree between edition 2204-D and Colin's table from 2308-F
