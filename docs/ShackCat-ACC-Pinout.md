# ACC cable wiring

Initial testing and development was carried out using a temporary cable constructed by cutting an off-the-shelf 13 pin DIN cable purchased from Amazon. The cable was cut and the connections "buzzed through" from the plug to the stripped cores to identify the colours. Solid core wire was then added to each of the six cores required and these wires were plugged into the development breadboard. 
The cable from the radio's ACC socket to ShackCat's case, as agreed on 2026-12-24. It replaces the earlier plan for a ready-made 13-wire cable, and that cable's wire colours. The cable has **not been made yet**: the first live capture used a breadboard.

## The parts

1. 13-pin DIN plug, into the radio's ACC socket
2. 4-pair twisted-pair cable, a metre or two at most if practical
3. 8-pin DIN plug, on the other end of the cable
4. 8-pin DIN chassis socket, on the case, wired to the Pico 2W

8-pin DIN connectors come in 262° and 270° layouts, which don't mate properly. **Check that the plug and the socket are the same kind.**

## The wiring

| 8-pin DIN | Wire | ACC pin | Signal | Pico 2W | In series, at the Pico |
|---|---|---|---|---|---|
| 1 | Blue | 5 | CLOCK | GP3 | 470 Ω |
| 2 | Blue-white | 2 | GND | GND | None |
| 3 | Orange | 4 | DATA2 | GP7 | 470 Ω |
| 4 | Orange-white | 2 | GND | GND | None |
| 5 | Green | 6 | CS | GP5 | 470 Ω |
| 6 | Green-white | 2 | GND | GND | None |
| 7 | Brown | 12 | CNT TX: heartbeat, out of the radio | GP21 | 470 Ω |
| 8 | Brown-white | 11 | CNT RX: heartbeat, back into the radio | GP20 | 470 Ω |

- Each of the three fast signals is twisted with its own ground. All three grounds go to ACC pin 2. The heartbeat is slow, so its two wires share a pair.
- Go by the pin numbers moulded into each connector. They don't run in order round a DIN connector, and the solder side is a mirror image of the front.
- CNT TX and CNT RX are named from the radio's side. The table already allows for that.
- **Don't link pins 11 and 12.** The Pico's firmware joins them ([pico-capture-design.md](pico-capture-design.md#heartbeat-link)).

## Pins left unconnected

**ACC pin 8 is the radio's 13.8 V. It must not touch anything.** It is next to pins 4, 7 and 12, and a short to a signal pin could damage the radio.

Pin 3 (DATA1) carries no data, so it is left out too. So are pins 1, 7, 9, 10 and 13.

## All the ACC pins

From the ACC jack diagram in the radio's manual.

| Pin | Function | Pin | Function |
|---|---|---|---|
| 1 | Power ON | 8 | **13.8 V** |
| 2 | GND | 9 | Reserve |
| 3 | DATA1 | 10 | Reserve |
| 4 | DATA2 | 11 | CNT RX |
| 5 | CLOCK | 12 | CNT TX |
| 6 | CS | 13 | Reserve |
| 7 | 3.3 V | | |

## Before plugging it in

- [ ] The 8-pin plug and socket are the same layout
- [ ] With a meter, each wire goes from its ACC pin to its DIN pin, and to nothing else
- [ ] ACC pin 8 is open to every other pin
- [ ] ACC pins 11 and 12 are open to each other
- [ ] From each signal pin of the chassis socket to its GPIO reads about 470 Ω
- [ ] The radio's power supply is off. Plug and unplug the cable only like that
