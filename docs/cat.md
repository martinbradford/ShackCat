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
