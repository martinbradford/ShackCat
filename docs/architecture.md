# Architecture

1. **Pico 2W** captures spectrum data from the ACC socket and forwards it to the Pi 4B.
2. **Pi 4B** (`ShackCat.Server`) talks to the radio over USB (CAT serial plus USB audio), merges in the Pico's spectrum frames, and serves clients using the SCU-LAN10 protocol.
3. **Clients** such as 101Cats connect over the LAN.

## Open decisions

- Pico to Pi link: USB CDC during development, a serial link over the GPIO header in the finished unit ([wiring](pico-board-wiring.md)). See [pico-capture-design.md](pico-capture-design.md).
- One server process, or separate processes per stream.
- Audio codec and sample rate on the network side (match SCU-LAN10).
