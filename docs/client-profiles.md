# Client profiles

The Windows client has four profile buttons, beside the frequency. Each holds a named copy of all the settings, for example one for "Home WAN", one for "Boat 5G" and one for "Marina WiFi".

- **Left click** loads the profile. An empty one only says that it is empty.
- **Right click** asks for a name and saves the current settings there, replacing what it held.

## What a profile holds

Everything in the window that can be set: Pi address, sound output and input, channel, audio link, repeat, both qualities, buffer size, Automatic, Minimum, Accept, "Only while there is sound" the CAT COM port, and the choices in the **Spectrum** window. It also holds the Pi's raw CAT port (`SHACKCAT_RAW_CAT_PORT`), which has no box in the window.

**Send transmit audio** is not part of a profile. It is always chosen by hand.

With Automatic on, the buffer size in a profile is only where the buffer starts.

## Loading while connected

1. Sending transmit audio stops. The Pi stops any transmission when that stream closes, or 1 s after its audio stops arriving if the network is down ([transmit.md](transmit.md#safety-rules)).
2. The window lists the sound devices. On a PC with many virtual ones this takes a few seconds, during which the window doesn't respond but receive audio goes on.
3. Receive audio stops, the settings change, and it starts again. Sending stays off until it is ticked again.

The CAT connection restarts only if the profile changes its COM port, address or port number. If the radio program had asked the radio for reports, they are switched on again at the new address.

If this computer doesn't have a profile's sound output or input, the present one is kept and a message says so. A missing COM port is kept as chosen, and the **CAT** line shows the problem.

## Where they are kept

In `%APPDATA%\ShackCat\client-profiles.json`, so each Windows user on each computer has their own. A file that can't be read as JSON is renamed to end in `.bad`, and the profiles start empty.

The first time it runs, the client copies the profiles and the other settings saved under the project's old name, SCU-LAN101, and leaves the old ones alone.

`ClientProfiles` saves every public property of `ClientSettings`, so a new setting is included once it is added there and to `ReadSettings` and `ShowSettings` in `MainForm`. A profile saved before a setting existed leaves that setting as it is.
