# Lessons learned

What this project has taught us so far, up to 2026-12-24. Each links to the details. Add to it when something surprises us.

## The spectrum and the ACC socket

- **The FTdx101D sends the same frames as the FTdx101MP.** On 2026-12-24 its signals matched Colin MM5AGM's documentation on an oscilloscope. The first live capture then gave 25 rows a second from both receivers, with frequencies that matched CAT and a picture that matched the radio's own. [acc-spectrum-interface.md](acc-spectrum-interface.md)
- **Start from work that is known to be right.** Keeping to Colin's packet format meant that his library read our Pico unchanged.
- **Sample when the data is steady.** The data line changes as the clock rises, so the Pico reads as it falls, with at least 244 ns to spare instead of a few. [pico-capture-design.md](pico-capture-design.md#sampling-edge-falling)
- **A simulated radio found the faults early.** The self-test inside the Pico ran for an hour, 89,999 frames, with no wrong bytes, before the real radio was connected.
- **Linux echoes what a serial port receives** until a program turns that off. The Pico's own data came back to it, was taken for commands, and restarted it. It now accepts a command only with silence on either side.
- **A count of lost rows needs a sensible start.** At every cold start about 625 rows are counted as lost, because the Pico starts about 25 seconds before the server opens its port. Nothing was wrong, but the number looked like a fault. The server now leaves out its first 6 seconds.
- **Not every signal on the screen is ours.** Interference at 7.054 to 7.066 MHz looked as if it might come from the Pi. It stayed at full strength with the Pi switched off, and later vanished by itself. Its source is unknown. Switch a suspect off before trying to cure it.

## Audio and the network

- **Pauses set the size of the buffer, not steady jitter.** Links are calm for minutes and then stop for 100 ms or more. Pings are a poor guide, so the client records the pauses in the audio itself. [audio.md](audio.md#windows-client-buffer)
- **Budget for total silence.** Covering the single longest pause kept the buffer above 300 ms because of a few bad moments. Accepting a set amount of silence in 10 minutes gives a much smaller one. [audio.md](audio.md#automatic-buffer-size)
- **One lost packet holds up everything behind it on TCP.** With UDP, and each block sent twice, a loss is repaired without a wait. Losses often come in runs, so the repeat must come well after the original. [audio.md](audio.md#udp-audio-link)
- **A wired network can lose packets as well.** The shack PC's Intel I226-V adapter did, until Energy Efficient Ethernet was turned off. A different cable and switch socket had made no difference. A driver update may turn the setting back on.
- **Bulky data must not fill the network's buffers.** On a slow link the rows would queue up in front of the audio. The spectrum feed now limits what is on its way. [spectrum.md](spectrum.md#the-feed)

## The radio's USB and CAT

- **The radio has two serial ports, and opening the wrong one can transmit.** Linux raises RTS and DTR when it opens a port. Use the one named `if00`, by its `by-id` name. [cat.md](cat.md#findings)
- **Losing the radio's mains is not like switching the radio off.** Switched off, its USB devices stay. Without mains they vanish, and return with new numbers. Closing the old port then hung for good, so the server leaves it behind.
- **Set the mode first, then the frequency.** Changing from USB to DATA-U moved the reading by 700 Hz.
- **Slow CAT answers must never hold up audio.** This caused two separate faults: a lock held while the radio answered broke up transmit audio, and waiting requests used up the server's threads. [audio.md](audio.md#long-pauses-that-werent-the-network), [transmit.md](transmit.md#tests-on-the-radio)
- **A simulated radio must be as slow as the real one.** One that answers at once hides that kind of fault.

## Running it

- **Memory cards can go bad quietly.** The Pi's old card gave back wrong data without reporting an error. A copy has to be checked against known checksums, not just against the card it came from. [pi-setup.md](pi-setup.md#a-spare-memory-card)
- **Test beside the real server, not on it.** The transmit and spectrum tests start their own copy with a simulated radio, so they can run while the station is in use.
- **Keep licences apart from the start.** The spectrum library shares no code with Colin's GPL work, so it could go under the BSD licence and be used in 101Cats. [spectrum.md](spectrum.md#the-c-library)
