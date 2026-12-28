# CAT command stream

Status: frequency, mode, transmit and power control confirmed on the FTdx101D. Raw CAT over the network tested against a simulated radio, and with questions on the real one (2026-12-15).

## Sources

- Yaesu's *CAT Operation Reference Manual* for the FTDX101MP/D, edition 1912-D.
- Measurements on Martin's FTdx101D connected to the Pi 4B.

## Findings

- The radio's USB cable presents a CP2105 dual serial bridge. On Linux, `if00` in `/dev/serial/by-id` is the **Enhanced** port (CAT) and `if01` is the **Standard** port (PTT/keying). Use the `by-id` name, since `ttyUSB` numbers can change.
- **Don't open the Standard port casually.** Linux raises RTS and DTR when a serial port is opened, which can key the radio, depending on its menu settings. `CatMonitor` refuses to open it.
- 38400 baud, 8N1, with RTS raised. `ID;` returns `ID0681;`.
- Reply time for `FA;`: median 5.0 ms, maximum 6.5 ms over 2,851 queries in 5 minutes, with audio capture running at the same time.
- The serial ports and sound card stay visible with the radio switched off. Detect "radio off" by CAT going unanswered, not by the devices disappearing.
- Cutting the radio's mains power is different: its USB hub drops out and comes back about 2 seconds later, with new `ttyUSB` numbers and a new sound card. The server then leaves the old port behind (closing it would hang for good, waiting for data that can't be sent), opens the port again through its `by-id` name, and confirms the release of any transmission it was making once the radio answers again. Until then it refuses to transmit, restart or shut down. `host/tests/transmit/test_unplug.py` checks this.
- Changing mode from USB to DATA-U moved the VFO A reading from 14.074050 to 14.074750 MHz (+700 Hz), and back again on return to USB. A client that sets both should set the mode first, then the frequency.
- **Don't use the band command `BS`.** It has no place for a receiver, and works on the one selected on the radio. Martin found with 101Cats that selecting the other receiver (`VS`) and going back makes the radio's screen flash and flicker. Both 101Cats and our client keep their own memory of each band, and set the frequency and mode of the receiver directly (`BandMemory.cs`).

## Raw Yaesu CAT over the network

`RawCatServer` gives each program what looks like the radio's own CAT port, at TCP port `SHACKCAT_RAW_CAT_PORT` (default 4534). It carries the radio's whole command set except for the commands below, and each answer goes only to the program that asked. Hamlib's simpler protocol stays as an option, on port 4532.

There are two ways to use it:

- **A program that can open a network connection:** give it `<Pi address>:4534`. Hamlib 4.6.2's own FTdx101D driver (model 1040) works this way against the simulated radio.
- **A program that needs a COM port:** see [Virtual COM port](#virtual-com-port).

### Rules

`CatCommand` decides on every command. Anything that isn't in Yaesu's CAT manual (1912-D) is refused. A refused command gets `?;`, the radio's own answer to a command it doesn't accept, and the log names it.

| Command | What happens |
|---|---|
| `TX1` | Goes through every check in [transmit.md](transmit.md), so it needs the lock off, live transmit audio from the same computer, and an FTdx101D that takes its audio from the Pi in that mode |
| `MX1`, `VX1`, `AC002`, `KY`, `EN`, `PB` | Refused: MOX, VOX, tuner start, and playing stored Morse, data or voice messages all transmit without those checks |
| `EX` for CAT rate, time-out and RTS | Refused: they could cut the Pi off from the radio |
| `EX` for RPTT select and PC keying | Refused: they could let a serial line key the radio |
| `EX` for the transmit time-out timer | Refused: it's the last protection if the Pi fails |
| `EX05...` | Refused, even to read: resets, SD card format and firmware update |
| Any `EX` setting, if the radio isn't an FTdx101D | Refused: the menu numbers above may be other settings there. Reading works. See [transmit.md](transmit.md#other-radios) |
| `AI1`, `AI0` | Auto Information on or off for this program only. With it on, the program gets every change the radio reports, whoever made it, in order. Programs that don't ask never see reports. The radio's own setting is the Pi's business: it stays on whatever programs ask for (see [Leaving the radio alone](#leaving-the-radio-alone)) |
| `PS0`, `PS1` | Switch the radio off and on, with the same checks as the dashboard |
| Other settings, while transmitting | Refused if they could change the frequency, mode, antenna or band, or raise the power over the limit |

Asked over the network on the real radio, 2026-12-15 (questions only, nothing was changed): 40 different commands all answered as in the manual, with a median of 16 ms and 95% within 53 ms, including the extra `ID;` that the Pi uses to find the end of each answer. The menu numbers matched too: CAT rate 38400, CAT time-out 10 ms, CAT RTS on, RPTT for data RTS, PC keying off, transmit time-out 3 minutes.

While it sends Auto Information, the radio loses part of a question every few seconds, and answers `?;` or nothing (seen on 2026-12-15 with 101Cats running). The Pi therefore asks once more before it passes on a refusal or gives up. Settings are never repeated, so a program should check any that matter. During a transmission, the safety checks need two failures in a row before they stop it for want of an answer.

Menu numbers come from the 1912-D manual. Check them against the radio after a firmware update.

There is no login: anyone on the LAN can control the radio. Don't expose the port to the internet.

## Leaving the radio alone

A CAT command counts as somebody using the radio, and stops its screen saver. So the server doesn't poll the radio while nothing happens. It works as 101Cats does: the radio reports every change by itself (Auto Information), and programs' questions are answered from what is known.

- **At rest** (receiving, and 2 s after the last change) the radio isn't sent anything. The dashboard's S-meter comes from the radio's `RM0` reports.
- **After any change**, whether reported by the radio or set by a program, the server asks for the status several times a second until 2 s after the last one. The radio doesn't report what is set by CAT.
- **While transmitting**, however it was keyed, it polls as it always did. The checks before and during a transmission always ask the radio itself, never the memory.
- **Programs' questions** go to the radio once. At rest, the same question is then answered from memory, for the settings that the CAT manual says are reported: frequency, mode, power, split, VFO, filters, gains and so on. The S-meter (`SM0`, `SM1`, `RM0`) comes from the reports, and `TX` from the server's own status. Questions that always reach the radio include menu items (`EX`), scope settings (`SS`), the clock (`DT`), and the other meters. A change of any setting clears the whole memory.
- **Auto Information** is on for as long as the server runs. `AI0` and `AI1` from a program only decide whether that program gets the reports.
- **If the reports stop**, the server sends `AI1;`, in case something switched them off, and logs it. While the Pico's spectrum shows that the radio is on, it waits a minute first, because each `AI1;` starts the screen saver's time again, and the radio sometimes leaves a gap of 2 s or more by itself. Without the spectrum it waits 5 s. If `AI1;` doesn't help, the wait doubles each time, up to a minute, or an hour with the spectrum. With no sign of life at all, it asks the radio whether it is on, so a radio switched off at its front panel is noticed after about 8 s.

The dashboard shows how long the radio has been left alone, and the last command sent to it. `/status` has the same under `cat`, with the last report, the number of times that `AI1;` was sent again, and the longest gap between two reports at rest. After an `AI1;` that worked, the last command isn't that one: the server then asks for the status for 2 s, in case it missed a change. `SHACKCAT_CAT_POLLING=1` brings back polling all the time.

Seen on the FTdx101D on 2026-12-27: with the server stopped, the screen saver started after its 15 minutes although the spectrum was streaming over the ACC socket. Starting the server again, which then polled, soon stopped it. With this version running, and no programs connected, the screen saver started 15 minutes after the last command.

## Virtual COM port

The Windows client can join a COM port to the Pi. It needs a **pair** of linked virtual COM ports from a separate driver: the client holds one, and the radio program opens the other.

1. Install a virtual COM port driver and make a pair, for example COM20 and COM21.
2. In the client, choose one of them as **CAT COM port**. It works while the client is open, even with the audio stopped. If the link breaks, the client asks for Auto Information again when it returns, if the program had it on.
3. In the radio program, choose the radio **FTdx101D** and the other COM port. Any speed works. Set PTT to **CAT**, not RTS or DTR.

### Which driver

Since April 2026, Windows 11 (24H2 and later) is [withdrawing trust](https://support.microsoft.com/en-US/Windows/Hardware/Drivers/the-windows-driver-policy) from drivers signed the old way. That affects **com0com**, the usual free choice: it may load at first and be blocked later. Choices found on 2026-12-15, none of them tried here yet:

| Driver | For | Against |
|---|---|---|
| [HHD Free Virtual Serial Ports](https://freevirtualserialports.com/) | Established company, free for home use, supports Windows 11, not a kernel driver | The free version's ports may need making again after a restart |
| [SerialLoom](https://www.serialloom.com/) | Free and open source, uses Windows' own serial driver. Can also connect a COM port to the Pi by itself, without the client | New project by one developer, with an unsigned installer |

## Network CAT for WSJT-X

`RigctlServer` speaks the part of Hamlib's rigctld protocol needed for VFO A frequency and mode, on `SHACKCAT_RIGCTL_PORT` (default 4532). In WSJT-X choose the rig **Hamlib NET rigctl** and enter `<Pi address>:4532` as the network server.

- Transmit requests go to `TransmitControl`, which refuses them unless transmit is unlocked and every check passes ([transmit.md](transmit.md)). Split is refused.
- There is no login: anyone on the LAN can tune the radio. Don't expose the port to the internet.
- Works with WSJT-X 3.1.0 (improved PLUS edition) on the laptop, 2026-12-13: it set the radio to 14.074000 MHz and DATA-U.
- Tested with Hamlib 4.6.2's `rigctl`: read and set frequency and mode, and refusal of transmit.
- Hamlib asks `\get_lock_mode` before every mode change. Without a valid answer it silently skips the change; without a second `RPRT 0` line it stalls for 20 seconds.

## Radio power

The client's **Radio on/off** button uses `POST /power/on` and `POST /power/off` on the Pi's web port. Martin confirmed it works on the radio, 2026-12-14.

- On: `PS1;` is sent twice, 1.3 s apart, with nothing else on the port in between. The first is the dummy data that the CAT manual asks for; the manual says to wait one to two seconds.
- Off: `PS0;`, then the Pi checks that the radio stops answering. It refuses while the radio is transmitting.
- There is no login, so anyone on the LAN can switch the radio.

## Open questions

- Which settings 101Cats expects from a network CAT connection.
