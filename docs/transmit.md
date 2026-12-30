# Transmit

Status: tested on the FTdx101D at 5 W into a dummy load (2026-12-13), first with tones made on the Pi, then with WSJT-X on the shack PC.

## How it works

1. The Windows client records a virtual cable and streams it to the Pi (`/transmit-audio`).
2. The program, such as WSJT-X, asks for transmit over its CAT connection.
3. `TransmitControl` checks everything below, sets the power limit, reads it back, and keys the radio with `TX1;`.
4. `TransmitAudio` plays the audio into the radio. It sends silence whenever the radio isn't keyed.

The client sends silence while the virtual cable is idle. On the laptop, the client got no audio from the cable before WSJT-X transmitted, so the Pi refused to key, and WSJT-X plays nothing until the radio is keyed.

On release, audio already received plays out first (at most 0.7 s).

A release (`TX0;` or `T 0`) counts from any CAT connection of the computer that keyed, not only the connection that keyed. A program whose link broke and came back sends its release on a new connection; on 2026-12-20, from the boat over 5G, ignoring it left the radio on air until it was forced off. A release from another computer is ignored and logged. Every key, release and refusal is logged with the computer and the route (`rigctl` or `raw CAT`).

## Safety rules

Keying is refused unless:

- the radio is an FTdx101D: it answers `ID;` with `ID0681;`. See [Other radios](#other-radios)
- transmit is unlocked: from the [dashboard](dashboard.md), or with `SHACKCAT_TX_ENABLE=1` at each start
- the dashboard hasn't limited that computer to receive only
- live transmit audio is arriving, from the same computer that asks to key. Only one program can send it at a time. A second one is refused, says which computer is sending, and starts by itself when that one stops
- the radio's menu takes that mode's transmit audio from USB, not from its microphone: on both bands, if split is on or the sub band transmits. See [Modes](#modes)
- the radio reads back a power setting at or below the limit (5 W by default)

The Pi stops the transmission if:

- it reaches the time limit: `SHACKCAT_TX_MAX_SECONDS` (20 s by default), or `SHACKCAT_TX_LONG_SECONDS` (180 s) while long transmissions are allowed on the dashboard, for WSPR
- the audio stops for 1 s, or its connection closes
- the program that keyed the radio disconnects. A connection that dies without closing, as on a mobile link, counts after about 10 s: the Pi probes quiet CAT connections (TCP keepalive) and gives up on data that goes unanswered for 10 s (`TCP_USER_TIMEOUT`)
- the radio stops answering, or its power, mode or transmit state changes (checked twice a second)
- someone presses **Stop transmitting** in the client or on the dashboard, locks transmit, or takes away that computer's permission
- the server stops

After a stop, the program must release its request before it can key again. If the radio doesn't confirm the release, the Pi keeps trying.

If the server crashes, the service set up by `tools/install-server.sh` runs `tools/release-transmit.sh` to release the radio. If the Pi itself fails, only the radio can help, so **set the radio's own transmit time-out timer**. It read 3 minutes on 2026-12-15 (menu item `EX030118`).

The Pi reads the SWR meter but doesn't stop for a high reading.

Unlocking needs the dashboard's password, but the audio and CAT connections have no login. While transmit is unlocked, any computer on the LAN that the dashboard hasn't limited can key the radio within these limits.

The Pi logs the highest audio level, power, ALC and SWR of every transmission.

## Modes

Every mode can transmit. Voice and data modes have menu settings (RADIO SETTING) that choose their transmit audio. With the microphone chosen, the radio would send the sound of the shack, so the Pi reads them before it keys, and refuses if they are wrong:

| Modes | Must be REAR | Must be USB |
|---|---|---|
| LSB, USB | SSB MOD SOURCE (`EX010111`) | REAR SELECT (`EX010112`) |
| AM, AM-N | AM MOD SOURCE (`EX010211`) | REAR SELECT (`EX010213`) |
| FM, FM-N | FM MOD SOURCE (`EX010310`) | REAR SELECT (`EX010312`) |
| DATA-L, DATA-U, DATA-FM, DATA-FM-N | DATA MOD SOURCE (`EX010413`) | REAR SELECT (`EX010414`) |

All were right on the radio on 2026-12-16. Transmitting has been tried on it only in DATA-U.

- CW, RTTY and PSK have no such setting, because the radio makes the signal itself. Keying puts it in transmit, but the Pi can't send Morse yet, and its audio isn't used. RTTY sends a steady carrier.
- AM and FM send a carrier even when there is no sound.
- Changing mode during a transmission still stops it.
- The client must be sending transmit audio in every mode, even CW: the Pi uses it to know that the link is alive.

## Other radios

The checks on this page were written for the FTdx101D and tried on no other radio. On another model a menu number can be a different setting, so a check could pass when it shouldn't. The Pi therefore asks the radio for its `ID` each time before it keys, and refuses unless the answer is `0681`. The reason appears on the dashboard and in the log, with the ID that it got. Unlocking transmit doesn't change this, and there is no setting for it.

On any other radio, including the FTdx101MP:

- receiving, tuning, the spectrum and reading by CAT aren't affected by this check
- a program can't change menu settings (`EX`) through the Pi, because the Pi knows only which of the FTdx101D's could key the radio or switch off its transmit time-out timer. It can still read them

To add a radio, check every menu number in `CatLink.WhyNotInMode` and `CatCommand` against its CAT manual, and try every rule on this page on the radio, into a dummy load. Only then let `CatLink.WhyNotThisRadio` accept its ID.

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

The time limit has since stopped two WSJT-X Tune transmissions on the real radio at 15 s.

From WSJT-X on the shack PC (wired, virtual cable, 60 ms buffer), an audio peak of 6% of full scale gave power 24 and ALC 3. At 31%, ALC was 56.

A full FT8 CQ from WSJT-X lasted 13.9 s. Recorded through the radio's monitor and decoded with `jt9`, it gave one clean decode at +36 dB with DT 0.2 s.

WSJT-X on the laptop (Wi-Fi, 500 ms buffer) sent 21 s of Tune with no gaps. Its **Test PTT** button keys the radio without any sound, so a silent key-up there doesn't mean the cable is faulty.

On the air, 2026-12-14: one WSPR transmission on 40 m from the shack PC at the 5 W setting got 50 spots, the furthest at 1,192 km, nearly all with zero drift. It ran for 106 s with no gaps.

The first WSJT-X transmissions broke up: the audio thread waited for a lock that was held while the radio answered CAT, for longer than the sound device's 40 ms buffer. `TransmitControl.Keyed` is now read without the lock. Afterwards, 15 s of Tune recorded through the radio's monitor was one unbroken tone, with no gaps or underruns. A simulated radio must answer as slowly as the real one (about 5 ms) to show this kind of fault.

- The power setting is separate for each mode: DATA-U read 10 W when AM read 5 W.
- The Pi leaves the power at the limit afterwards. It doesn't restore the earlier setting.

## Safety tests

`host/tests/transmit/run.sh` checks every rule on this page: each way a transmission may start, must be refused or must stop, over both audio links and in both audio formats, then recovery from a crash, switching the radio on and off, the dashboard, and raw CAT. It runs on the Pi with a separate copy of the server and a simulated radio, so the real radio and the installed server aren't touched. Run it before installing any change that affects transmit. It takes about 10 minutes.
