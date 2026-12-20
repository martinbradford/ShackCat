# SCU-LAN101 ACC Plug Wiring Notes

Session date: 2026-12-17

## Purpose

Record of the 13-pin ACC plug wiring for the SCU-LAN101 project: the wire colour at each pin, the pin functions from the radio's ACC jack diagram, and the subset of pins planned for use.

Status: the cable has **not yet been assembled**. Assembly is planned for after the boat trip. Check the wire colours against the physical cable before soldering.

## Full plug pinout (wire colours)

Colours as read from the cable, pin 1 being the thin brown wire.

| Pin | Wire colour | ACC function (radio side) |
|---|---|---|
| 1 | Thin brown | Power ON |
| 2 | Thick red | GND |
| 3 | Thick blue | DATA1 |
| 4 | Thick green | DATA2 |
| 5 | Thin black | CLOCK |
| 6 | Unpaired white | CS |
| 7 | White paired with the thick blue | 3.3V |
| 8 | White paired with the thick green | 13.8V |
| 9 | Thin yellow | Reserve |
| 10 | Unused (per the diagram) | Reserve |
| 11 | Thin blue | CNT RX |
| 12 | Thin orange | CNT TX |
| 13 | Unused (per the diagram) | Reserve |

## Pins to be used

Pins currently planned for use, with ground on pin 2:

| Pin | Wire colour | Function |
|---|---|---|
| 2 | Thick red | GND |
| 4 | Thick green | DATA2 |
| 5 | Thin black | CLOCK |
| 6 | Unpaired white | CS |
| 11 | Thin blue | CNT RX |
| 12 | Thin orange | CNT TX |

## Notes

- **TX/RX direction:** CNT RX and CNT TX are labelled from the radio's side. The device's TX connects to the radio's CNT RX (pin 11), and the device's RX connects to the radio's CNT TX (pin 12).
- **Pin 5 versus pin 6:** pin 5 is the thin black wire and the unpaired white wire is pin 6. These were briefly confused while the pinout was being recorded, so verify them against the cable.
- **Pins 10 and 13** are shown as unused on the diagram. Pin 9 is marked Reserve on the radio diagram, though a thin yellow wire is present on the cable.
- The pin functions come from the radio manual's ACC jack diagram (item 16, 13-pin jack for connecting an external device).

## Pin layout reference (ACC jack diagram)

1. Power ON
2. GND
3. DATA1
4. DATA2
5. CLOCK
6. CS
7. 3.3V
8. 13.8V
9. Reserve
10. Reserve
11. CNT RX
12. CNT TX
13. Reserve

## Pre-assembly checklist

- [ ] Confirm pin 1 (thin brown) on the plug
- [ ] Confirm pin 5 (thin black) and pin 6 (unpaired white)
- [ ] Confirm pins 11 and 12 (thin blue, thin orange)
- [ ] Confirm TX/RX crossover at the device end
- [ ] Continuity-test each wire before connecting to the radio
