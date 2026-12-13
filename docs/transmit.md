# Transmit

Status: tested on the FTdx101D at 5 W into a dummy load (2026-12-13), with tones made on the Pi. Not yet tested from WSJT-X on Windows.

## How it works

1. The Windows client records a virtual cable and streams it to the Pi (`/transmit-audio`).
2. The program, such as WSJT-X, asks for transmit over its CAT connection.
3. `TransmitControl` checks everything below, sets the power limit, reads it back, and keys the radio with `TX1;`.
4. `TransmitAudio` plays the audio into the radio. It sends silence whenever the radio isn't keyed.

On release, audio already received plays out first (at most 0.7 s).

## Safety rules

Keying is refused unless:

- `SCULAN101_TX_ENABLE` is `1`
- live transmit audio is arriving, from the same computer that asks to key
- the radio is in DATA-U or DATA-L
- the radio reads back a power setting at or below the limit (5 W by default)

The Pi stops the transmission if:

- it reaches the time limit (15 s by default)
- the audio stops for 1 s, or its connection closes
- the program that keyed the radio disconnects
- the radio stops answering, or its power, mode or transmit state changes (checked twice a second)
- someone presses **Stop transmitting** in the client, or the server stops

After a stop, the program must release its request before it can key again. If the radio doesn't confirm the release, the Pi keeps trying.

If the server crashes, systemd should run `tools/release-transmit.sh` through `ExecStopPost`. If the Pi itself fails, only the radio can help, so **set the radio's own transmit time-out timer**. Martin has it at 2 minutes.

There is no login. While transmit is unlocked, anyone on the LAN can key the radio within these limits.

## Tests on the radio

5 W setting, 14.074 MHz, DATA-U, dummy load, 1500 Hz tone. Meters are the radio's `RM5`, `RM4` and `RM6`, from 0 to 255.

| Tone peak (of full scale) | Power | ALC | SWR |
|---|---|---|---|
| 3% | 9 | 3 | 0 |
| 6% | 26 | 3 | 0 to 13 |
| 12% | 32 | 59 | 0 to 13 |
| 24% | 32 | 59 | 0 to 13 |

These used the Pi's playback volume for the radio at -20 dB. The ALC starts to act between 6% and 12%, so turn the sending program's level well down.

| Event | Back in receive after |
|---|---|
| Normal release | 0.25 to 0.37 s (includes 0.1 s of buffered audio) |
| Audio link cut | 0.19 s |
| Server killed while transmitting | about 0.15 s |

The time limit, power change, mode change, second program, second computer, unanswering radio and refused release were tested only against a simulated radio.

- The power setting is separate for each mode: DATA-U read 10 W when AM read 5 W.
- The Pi leaves the power at the limit afterwards. It doesn't restore the earlier setting.
