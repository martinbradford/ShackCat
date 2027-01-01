# Wiring the Pico on the Pi's GPIO header

The finished unit has a plain Pico 2 on a ProtoMate board that sits on the Pi 4B's GPIO header, with a serial link in place of the USB cable. The same board also works off the Pi, over USB.

The first board was built at the end of 2026 and has worked on the radio both ways. See the [results](#results).

The radio's side, from the 8-pin DIN socket to the Pico, is in [ShackCat-ACC-Pinout.md](ShackCat-ACC-Pinout.md).

## Pico to GPIO header

Pin numbers are physical positions.

| Signal | Pico pin | Pi header pin | In series |
|---|---|---|---|
| Data, Pico to Pi | 21, GP16 (TX) | 29, GPIO5 (RXD3) | 470 Ω |
| Data, Pi to Pico | 22, GP17 (RX) | 7, GPIO4 (TXD3) | 470 Ω |
| Pi is ready | 24, GP18 (CTS) | 26, GPIO7 (RTS3) | 470 Ω |
| Pico is ready | 25, GP19 (RTS) | 31, GPIO6 (CTS3) | 470 Ω |
| Ground | 23, GND | 25, GND | None |
| 5 V | 39, VSYS | 2, 5 V | Schottky diode (1N5817 or 1N5819), stripe towards the Pico |
| Debug data | SWDIO pad | 18, GPIO24 | None |
| Debug ground | GND pad | 20, GND | None |
| Debug clock | SWCLK pad | 22, GPIO25 | None |

- Any ground pins will do on either board.
- **Don't connect** Pico pins 40 (VBUS) or 36 (3V3 out) to the Pi.
- The diode lets USB be plugged in while the board is on the header. **Without it, never connect both.**
- Fit or remove the board only with the Pi's power unplugged. The header's 5 V stays on after a shutdown.
- Ours has the Pico on header pins in sockets, so it can be taken out for the meter checks. If you solder it flat instead, put insulating tape underneath: it has bare test pads there.
- The debug pads are for loading firmware from the Pi with OpenOCD. That hasn't been tried. USB with the BOOTSEL button always works, so keep both reachable.

UART3 is used, not the usual GPIO 14 and 15, so that the Pi's Bluetooth and boot console stay as they are.

## Moving from USB to the header

The firmware has both links from version 0.2.0. It uses the serial one while the server is heard there, and USB otherwise.

1. Load firmware 0.2.0 or later and check it over USB.
2. In `/boot/firmware/config.txt`, add `dtoverlay=uart3,ctsrts`.
3. Shut the Pi down, unplug its power, unplug the Pico's USB cable and fit the board.
4. Power up. `ls /dev/ttyAMA*` shows the new port, `/dev/ttyAMA3`.
5. In `tools/env.local.sh`, set `SHACKCAT_PICO_PORT` to that port and `SHACKCAT_PICO_LINK=serial`, then restart the server.

To check the link by itself, stop the server and run `python3 tools/check_pico_capture.py --serial --port /dev/ttyAMA3`.

To go back to USB, undo step 5 and plug the USB cable in.

## Results

On our FTdx101D, over the serial link, with a plain Pico 2, firmware 0.2.0 and the port `/dev/ttyAMA3`:

| Date | Length | Rows from each receiver | Missing | Damaged |
|---|---|---|---|---|
| 2027-01-01 | 1 hour, with audio and CAT running | 90,007, at 25 a second | 0 | 0 |

The link never dropped, and the Pi stayed between 37 and 42 °C.
