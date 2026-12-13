# USB audio

Status: receive audio confirmed on the FTdx101D (2026-12-13). Transmit audio not tested.

## Sources

- Measurements on Martin's FTdx101D connected to the Pi 4B.

## Findings

- The radio's sound device is a TI PCM2903C, ALSA name `hw:CARD=CODEC,DEV=0`. Use the name, since card numbers can change.
- Receive: 48 kHz, 16-bit, stereo (44.1 kHz and lower rates are also offered). Transmit side: 32, 44.1 or 48 kHz, 16-bit.
- ALSA offers no receive volume control for this device; only the transmit (playback) side has one.
- FT8 audio arrived on the left channel at about -21 dBFS. The right channel was close to silent at first, and later the same day carried audio at about -34 dBFS.
- Bare ALSA capture with 5 ms periods and a 20 ms buffer ran for 5 minutes with no overruns. The .NET server had one overrun in 2 minutes with a 20 ms buffer, so it uses a 200 ms buffer. Periods stay at 5 ms, so this adds no delay in normal running. With that change it streamed for 30 minutes (359,955 blocks) with no overruns or lost blocks, to a test client on the Pi itself. Across Wi-Fi to a browser on the shack PC, no blocks were lost, but there were 4 short playback gaps, each paired with a skip. The likely cause is brief Wi-Fi or browser stalls longer than the page's 80 ms buffer; retest on Ethernet to confirm.
- WSJT-X on the shack PC decoded a full 20 m FT8 band from this stream (Pi, Wi-Fi, browser, Voicemeeter). Most DT values were 0.2 to 0.8 s. DT also includes clock errors at both ends, so it is not a direct latency measurement.

## Open questions

- Is the right channel the sub receiver?
- Audio format used on the network by the SCU-LAN10.
