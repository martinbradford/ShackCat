# USB audio

Status: receive audio confirmed on the FTdx101D (2026-12-13). Transmit audio confirmed from the Pi; see [transmit.md](transmit.md).

## Sources

- Measurements on Martin's FTdx101D connected to the Pi 4B.

## Findings

- The radio's sound device is a TI PCM2903C, ALSA name `hw:CARD=CODEC,DEV=0`. Use the name, since card numbers can change.
- Receive: 48 kHz, 16-bit, stereo (44.1 kHz and lower rates are also offered). Transmit side: 32, 44.1 or 48 kHz, 16-bit.
- ALSA offers no receive volume control for this device; only the transmit (playback) side has one.
- FT8 audio arrived on the left channel at about -21 dBFS. The right channel was close to silent at first, and later the same day carried audio at about -34 dBFS.
- Bare ALSA capture with 5 ms periods and a 20 ms buffer ran for 5 minutes with no overruns. The .NET server had one overrun in 2 minutes with a 20 ms buffer, so it uses a 200 ms buffer. Periods stay at 5 ms, so this adds no delay in normal running. With that change it streamed for 30 minutes (359,955 blocks) with no overruns or lost blocks, to a test client on the Pi itself. To a browser on the shack PC, no blocks were lost on either Wi-Fi (4 gaps, 4 skips) or Ethernet (3 gaps, 2 skips). Martin saw the gaps line up with activity on the PC, such as starting another program, so they point to the browser: the test page schedules sound on the page's main thread with only 80 ms in hand. Run lengths weren't matched, so the counts don't compare the two networks.
- WSJT-X on the shack PC decoded a full 20 m FT8 band from this stream (Pi, Wi-Fi, browser, Voicemeeter). Most DT values were 0.2 to 0.8 s. DT also includes clock errors at both ends, so it is not a direct latency measurement.

## Windows client buffer

`JitterBuffer` holds a set amount of audio (60 ms by default) and plays up to 0.05% fast or slow to follow the difference between the radio's and the PC's sound clocks. Checked on the Pi:

- Simulated clock errors of +/-100 ppm for 20 minutes: no gaps.
- Simulated 40 ms network pauses every 10 s: no gaps. A 150 ms pause gives one gap and recovers.
- Live audio from the server for 90 s: no gaps or lost blocks, with at least 15 ms to spare.

First run on Windows (laptop, Wi-Fi, a TV streaming in the same room, 60 ms buffer): 1 gap, no skips and no lost blocks in 2 minutes, with WSJT-X decoding a full band. Wired not yet measured.

**Wi-Fi pauses, not steady jitter, set the buffer size.** At 120 ms the laptop had 8 gaps in 4 min 35 s. Pings from the Pi every 20 ms for 4 minutes showed the laptop typically at 2.5 ms, but with six stalls of 58 to 114 ms spaced 2 to 4 s apart, then one of 146 ms about 90 s later. The router never took over 0.4 ms, so the pauses are on the laptop's Wi-Fi, possibly from scanning for other networks (not confirmed).

The client's own records (laptop, Bluetooth headset off, 60 ms buffer) showed quiet spells of minutes with no pause over 46 ms, then a burst: 267 ms at 15:00:55, and a run of 58 to 170 ms over about 2 s at 15:01:07. Sound card waits never passed 22 ms. Bluetooth is therefore not the only cause. Pings are a poor guide here: they got worse when no audio was flowing.

Further tests on the laptop, 2026-12-13:

- Bursts came about every 2 minutes, whether Windows Wi-Fi scanning was on (longest pause 318 ms) or off (274 ms). Results from 15:21 to 15:30 are discarded because a faulty test on the Pi disturbed the network.
- Roaming on the mesh was already off for the laptop.
- During its worst burst in an 8-minute run (290 ms), the main access point answered in 1 ms and its two Wi-Fi-linked satellites in 10 ms. The pauses therefore look specific to the laptop.
- A 300 ms buffer still gave an occasional gap. Use 500 ms on this laptop.

**Lost packets on a wired link cause pauses too.** On 2026-12-14 the shack PC, on Ethernet, had 8 gaps in about 3 minutes at 60 ms, from pauses of 49 to 70 ms. The Pi had resent 18 of 74,153 packets on that connection, and TCP holds back later audio until a lost packet is replaced. Pings of 20,000 packets lost 6 to the shack PC and none to the router or the main access point, so the loss is on the shack PC's own leg. A different cable in a different switch socket made no difference (7 lost in 20,000), which points to the PC's network adapter or its driver.

**Turning off Energy Efficient Ethernet stopped that loss.** The shack PC's adapter is an Intel I226-V (driver 2.1.5.7), a chip with a [known history of dropouts](https://www.tomshardware.com/news/intel-patches-stuttering-ethernet-issues-but-its-just-a-workaround-for-now) linked to this power-saving feature. With it off, pings of 20,000 and then 80,000 packets lost none, and in the 7 minutes after the change settled the audio had no pause long enough to enter the log. The adapter also restarted when the setting changed, so if loss returns, check the setting first: a driver update may turn it back on. The setting is in Device Manager, under the adapter's **Advanced** tab.

The client records every pause over 40 ms, from the network or the sound card, shows the latest, and reports to the Pi's log at each gap and once a minute.

The client notes three kinds of pause: **network** (no audio arrived), **sound card** (it didn't ask for audio), and **this program** (a raised thread that should run every 10 ms was held up). A network pause with a program pause at the same time means that the PC was too busy. One without it means that the audio really did arrive late. Incoming UDP audio has its own thread at Windows' "Pro Audio" priority, the program runs at High priority, and it opts out of Windows' power throttling.

## Automatic buffer size

`JitterBuffer.Automatic` remembers how deeply each pause of the last 10 minutes drained the buffer, and picks the smallest size, from 40 to 500 ms, that would have kept the total silence within the accepted amount. 20 ms is added on top. It is on by default, in the client for receive and on the Pi for transmit.

- **Accept** in the client sets the silence allowed in 10 minutes, 500 ms by default. Many short gaps count the same as one long one of that total length. With 0 it covers the longest pause it has seen. The Pi uses 0 for transmit audio.
- **Minimum** in the client keeps the size from going lower, 40 ms by default. It suits a link that is calm for minutes and then has a storm of pauses, such as the laptop's Wi-Fi: within the accepted silence, the size otherwise comes down between storms. Raising it takes effect at once.
- **Buffer needed** in the client is the smallest buffer that would have avoided every gap since the counts were reset. After a gap it says "at least", because pauses during the refill can't be measured. Stops over 600 ms count as lost connections and are left out. After 30 minutes without a gap it also says if the minimum could come down, keeping 20 ms to spare.
- There is no separate limit on the length of a single gap: that would tie the buffer to the longest pause again.
- If a gap shows the buffer is too small, it grows at once. Otherwise it changes by playing at most 0.05% fast or slow, which moves a 1500 Hz tone by less than 1 Hz. Shrinking uses 0.025%, 15 ms a minute, and waits for the first 2 minutes.
- Pauses over 600 ms count as lost connections and are ignored.

The first version covered the single longest pause of 15 minutes and shrank by 5 ms a minute. On 2026-12-14 that held the laptop at 316 to 326 ms over 5G because of a few early pauses. A second version limited the number of gaps, but took no account of their length. The present one was simulated on the pauses logged that day, as average size and silence per 10 minutes:

| Pauses | Accept 0 | Accept 250 | Accept 500 | Accept 1000 |
|---|---|---|---|---|
| 5G hotspot, 38 min | 211 ms, 79 | 138 ms, 253 | 112 ms, 395 | 88 ms, 689 |
| Laptop on house Wi-Fi, 104 min | 237 ms, 83 | 125 ms, 250 | 91 ms, 427 | 63 ms, 763 |

The log keeps only the last five pauses before each report, so the real links are worse than these runs.

### What causes the laptop's pauses over a phone hotspot

Pauses of about 100 to 200 ms come once a minute. Turning off Windows' Wi-Fi scanning on 2026-12-14 made no difference. Waking the phone at about 17:13:35 brought a run of pauses of 200 to 351 ms, with no packets lost. The phone is therefore a suspect, as well as the 5G network and the laptop. A USB cable to the phone has not been tried yet.

### Storms of pauses on house Wi-Fi

On 2026-12-14 the laptop's gaps came in storms of 1 to 5 seconds, made of pauses mostly of 80 to 120 ms, with minutes of calm between. TCP and UDP fared alike, and almost no packets were lost. Opening Windows' list of networks, which starts a scan, set off the same kind of storm. The adapter is an Intel AX210, driver 24.30.1.1.

With Windows location services and Wi-Fi scanning (`netsh wlan set autoconfig`) both off, 10 min 39 s brought 5 gaps and 390 ms of silence, against 21 gaps and 860 ms in 12 minutes before. Storms about 6 minutes 2 seconds apart remained (18:04:45, 18:10:47). The same interval showed with everything on (17:36:38, 17:42:40, 17:48:41, 17:54:43), so something else has a timer. The mesh is unlikely: the Deco's **Mesh Technology** switch, which [controls 802.11k/v](https://community.tp-link.com/us/home/kb/detail/380), the part that asks devices to look for other access points, has long been off for this laptop. That leaves the adapter's driver as the main suspect.

The same timer showed on 2026-12-15: storms at 14:22:42, 14:28:42 and 14:34:45, then one predicted for 14:40:47 came at 14:40:45, with no packets lost over UDP. The next came at 14:45:11 and 14:45:45 instead of 14:46:47, and others between don't fit the interval either.

Disabling **Channel-Load usage for AP Selection** in the adapter's settings, with the other two still off, didn't help: storms came at 18:16:34, 18:22:35 and 18:28:34, still 6 minutes apart, and at other times too. The 61 s without audio from about 18:21:34 was probably the laptop going to sleep (Martin).

## Audio formats

Each direction has its own format, chosen in the client with **Receive quality** and **Send quality**. Both can be changed while that direction is stopped.

| Format | On the network | Sound | TCP | UDP |
|---|---|---|---|---|
| **Full** (default) | 48 kHz, 16-bit | Everything the radio's USB sound device gives | 0.84 Mbit/s | 1.6 Mbit/s |
| **Narrow** | 12 kHz, 16-bit | Flat to 5 kHz, nothing above 6.5 kHz | 0.27 Mbit/s | 0.46 Mbit/s |

- The figures are for one channel in one direction, including IP headers. UDP costs more because every block is sent twice. The client shows the measured figure beside the link's state. Playing **Both** channels doubles it.
- Transmit audio is sent as one channel, the average of left and right, so a program that plays on one side only comes out at half level. Until 2026-12-15 Full over TCP sent both.
- Narrow covers voice, CW, and digital modes up to 5 kHz of audio, with the radio's samples kept at 16 bits. Measured on the Pi, from the radio's 48 kHz samples to the client's: no change in level up to 5 kHz, false signals at least 85 dB down, and noise 99 dB below full scale, the same as Full. No digital mode has been decoded through it yet.
- The filters add 2.7 ms of delay.
- It costs the Pi about 2% of one processor core for each direction.

The client asks with `format=narrow&channels=left` (or `right`, `both`, `mixed`), and offers the WebSocket subprotocol `sculan101-formats`. If the Pi doesn't accept that, the client stops and says the Pi needs updating. Without it, the Pi ignores `format` and refuses narrow transmit audio, which an older program would play four times too fast. `host/tests/transmit/test_formats.py` checks this, and the pitch and level of what reaches the radio.

## Transmit audio only while there is sound

With **Only while there is sound** ticked, as it is by default, the client sends no audio after 200 ms of silence (below -80 dB). Every 10 ms it tells the Pi how many silent blocks to put in, about 0.04 Mbit/s. So:

- Sound is sent the moment it arrives, without waiting for PTT or for the radio, which would add delay. Measured with the real client code against the simulated radio: 131 to 150 ms from the cable to the radio's sound device with a 100 ms buffer, with no difference beyond the spread between runs whether ticked or not.
- The Pi's buffer stays full, so the timing doesn't change when the sound starts.
- The transmit checks still see that the link is alive, and stop the radio within about a second if it isn't.

Anything playing into the cable is sent, even while the radio receives. Untick it to send all the time.

Over TCP, such a message is the sequence number and one byte, the number of silent blocks. Over UDP it is the header alone, with type 3 and that number in the repeat age. Both need the WebSocket subprotocol `sculan101-silence`, which also covers the formats.

## UDP audio link

The client's **Audio link** box chooses how audio travels, one at a time, in both directions:

- **Original (TCP)**: nothing is ever lost, but one lost packet holds up everything behind it. This is the default.
- **Enhanced (UDP)**: packets are never held up, and each one repeats an earlier block, so a lost packet is replaced from a later one. CAT, status and the radio's power button stay on TCP.

The buffer tunes itself the same way on both. Changing the link while **Automatic** is ticked starts the buffer again from 100 ms.

How a UDP link is set up:

1. The client opens the usual WebSocket with `link=udp` added: `/audio?link=udp&channels=left` (or `right`, `both`, `mixed`), or `/transmit-audio?...&link=udp`.
2. The Pi answers with the text `udp <port> <token>`. The port is the web page's own number, but UDP.
3. A listener sends a hello packet every second, which tells the Pi where to send and how far behind to repeat each block, and keeps firewalls open. A sender just sends audio.
4. The link ends when the WebSocket closes, so the transmit stops work as before. It also ends after 10 s without a hello, or 5 s without transmit audio.

Packets count only with the right token and from the address that opened the WebSocket. The token is not encryption: the link is meant for the home network or a VPN.

Packet layout, little-endian:

| Bytes | Content |
|---|---|
| 0 | Version, 1 |
| 1 | 1 hello, 2 audio, 3 silence |
| 2 | Channels, 1 or 2, plus 16 for the narrow format |
| 3 | Repeat age: how many packets ago the repeated block was first sent, 0 for no repeat. In a hello, the wanted repeat delay in units of 5 ms, 0 if not said |
| 4-11 | Token |
| 12-15 | Sequence number |
| 16-19 | Sender's clock in microseconds, for measuring changes in delay |
| 20-499 | Audio, 480 bytes of 16-bit samples: 5 ms of one channel, or 2.5 ms of two. Narrow: 120 bytes for 5 ms of one channel, 240 for two |
| After it | The repeated block, the same size, if there is one |

- A 10 ms block with its repeat would not fit in one network packet, hence 5 ms. A packet is 980 bytes, or 1.6 Mbit/s for one channel.
- Only the channel being played is sent. Transmit audio is sent as the average of left and right, so a program that plays on one side only comes out at half level.
- Repeating the block just before was tried first. Lost packets often come in runs, which took the repeat too, so it was moved to 20 ms. On 2026-12-15 a storm on the laptop's Wi-Fi lost 10 packets, of which 3 were in too long a run to repair, so the client's **Repeat** box now sets how far behind it comes: 80 ms by default, 20 to 200 ms. Runs of up to that length are repaired, with no more traffic. The client never asks for more than half its buffer, so that the repeat comes in time. Transmit audio keeps to 20 ms, as does an older client or Pi.

Simulated on the Pi with the real server and client code, 60 to 90 s each (automatic buffer):

| Network | TCP: breaks heard, buffer | UDP: breaks heard, buffer |
|---|---|---|
| 0.5% lost, 2 ms round trip | 0, 300 ms | 0, 45 ms |
| 1% lost with jitter, 50 ms round trip | 1, 209 ms | 0, 100 ms |
| 1% lost in runs, 50 ms round trip | 2, 273 ms | 2 of a few ms each, 100 ms |

The second row was measured with the repeat still at 5 ms. UDP can't help when the whole link pauses, as Wi-Fi and 5G sometimes do, so the buffer still has to cover that. Not yet tried on the real links. To compare on the shack PC (about 80 ms over TCP on 2026-12-14) and the laptop over 5G and a VPN (about 370 ms), see the Pi's log, which names the link in each line.

## Long pauses that weren't the network

On 2026-12-15 the wired shack PC had pauses of 160 to 555 ms over TCP, while 20,000 pings lost nothing. Some ended at the same instant as a refused transmit request. Requests that wait for the radio's CAT answer each hold one of the server's threads. .NET starts with one per processor and adds more slowly, so a few requests during a slow answer held up the audio as well. The server now keeps 100 ready, and `host/tests/transmit/test_busy.py` checks it.

A 2.2 s pause at 12:10:47 the same day was different: ALSA reported input/output errors on the radio's sound device in both directions, with no USB disconnection. The server waited 2 s before trying again. It now tries every 200 ms. The cause of the stall isn't known. The Pi was building software at the time, but did so again without a stall.

These gaps were not caused by the automatic buffer: no size that is comfortable to use would have covered them.

## Open questions

- Is the right channel the sub receiver?
- Audio format used on the network by the SCU-LAN10.
