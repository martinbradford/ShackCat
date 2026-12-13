# CAT command stream

Status: read-only queries confirmed on the FTdx101D over USB (2026-12-13).

## Sources

- Measurements on Martin's FTdx101D connected to the Pi 4B.

## Findings

- The radio's USB cable presents a CP2105 dual serial bridge. On Linux, `if00` in `/dev/serial/by-id` is the **Enhanced** port (CAT) and `if01` is the **Standard** port (PTT/keying). Use the `by-id` name, since `ttyUSB` numbers can change.
- **Don't open the Standard port casually.** Linux raises RTS and DTR when a serial port is opened, which can key the radio, depending on its menu settings. `CatMonitor` refuses to open it.
- 38400 baud, 8N1, with RTS raised. `ID;` returns `ID0681;`.
- Reply time for `FA;`: median 5.0 ms, maximum 6.5 ms over 2,851 queries in 5 minutes, with audio capture running at the same time.
- The serial ports and sound card stay visible with the radio switched off. Detect "radio off" by CAT going unanswered, not by the devices disappearing.
- Changing mode from USB to DATA-U moved the VFO A reading from 14.074050 to 14.074750 MHz (+700 Hz), and back again on return to USB. A client that sets both should set the mode first, then the frequency.

## Direction

Raw Yaesu CAT is to be the main way programs control the radio, at Martin's request; Hamlib stays as an option. Talking to the radio already uses raw CAT (`CatLink`); Hamlib's protocol is only used between WSJT-X and the Pi. Raw access must still block transmit commands until transmit has been tested, and must keep replies to different programs apart.

## Network CAT for WSJT-X

`RigctlServer` speaks the part of Hamlib's rigctld protocol needed for VFO A frequency and mode, on `SCULAN101_RIGCTL_PORT` (default 4532). In WSJT-X choose the rig **Hamlib NET rigctl** and enter `<Pi address>:4532` as the network server.

- **Transmit is refused**: `T 1` gets an error, and no transmit command exists in the code. Split is refused too.
- There is no login: anyone on the LAN can tune the radio. Don't expose the port to the internet.
- Works with WSJT-X 3.1.0 (improved PLUS edition) on the laptop, 2026-12-13: it set the radio to 14.074000 MHz and DATA-U.
- Tested with Hamlib 4.6.2's `rigctl`: read and set frequency and mode, and refusal of transmit.
- Hamlib asks `\get_lock_mode` before every mode change. Without a valid answer it silently skips the change; without a second `RPRT 0` line it stalls for 20 seconds.

## Open questions

- Which settings 101Cats expects from a network CAT connection.
- How network clients should be stopped from keying the radio by accident, and how PTT is dropped if a client disappears.
