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

## Open questions

- Which settings 101Cats expects from a network CAT connection.
- How network clients should be stopped from keying the radio by accident, and how PTT is dropped if a client disappears.
