# Setting up the Pi

How to build the Pi from a blank card. The server itself comes entirely from this repository. The list at the end says what doesn't.

1. Write **Raspberry Pi OS (64-bit)** to a card with Raspberry Pi Imager. Set the user name, password and host name there. This Pi runs the Debian 13 version, with the user in the `dialout` and `audio` groups, which is usual for the first user.
2. Connect the Pi by network cable, and the radio by USB. If a cable isn't possible, see [wifi.md](wifi.md) first.
3. Install Git (`sudo apt install git`) and the [.NET 10 SDK](https://learn.microsoft.com/dotnet/core/install/linux-scripted-manual). This Pi has the SDK in `~/.dotnet`.
4. Clone this repository.
5. Copy `tools/env.example.sh` to `tools/env.local.sh` and edit it:
   - `SHACKCAT_CAT_PORT`: the name in `/dev/serial/by-id` that contains **`if00`**. Never use `if01`, which can key the radio.
   - `SHACKCAT_AUDIO_DEVICE=hw:CARD=CODEC,DEV=0`
   - the transmit settings: see [transmit.md](transmit.md).
6. Optional: to switch the radio's power supply from the dashboard, through a **TP-Link Tapo** smart socket (no other brand yet), create `~/.config/shackcat/tapo.env` as in [psu-power-control.md](psu-power-control.md#setting-it-up).
7. Run `tools/install-server.sh`. It builds the server, installs it and starts it. The first time, it may also ask you to run one command with `sudo`, so that the server starts with the Pi.
8. Open `http://<the Pi's address>:8080` to check the radio's frequency and sound. Then set the dashboard's password: see [dashboard.md](dashboard.md).

Reserve the Pi's address in the router, so the clients can always find it.

## The service

`shackcat` runs under the user's own account. It starts with the Pi, restarts 2 seconds after a crash, and tells the radio to stop transmitting whenever the server ends.

| To | Run |
|---|---|
| Install a newer version | `tools/install-server.sh` |
| See whether it's running | `systemctl --user status shackcat` |
| Restart it | `systemctl --user restart shackcat` |
| Follow the log | `journalctl _SYSTEMD_USER_UNIT=shackcat.service -f` |

The program is in `~/.local/share/shackcat/server`, with the version before it in `server.previous`. It reads its settings from `tools/env.local.sh` at each start.

Transmit starts locked unless `SHACKCAT_TX_ENABLE=1` is in `tools/env.local.sh`. Unlock it from the [dashboard](dashboard.md), which also restarts the server and shuts down the Pi.

Cutting the Pi's power in the middle of a transmission leaves only the radio's own time-out timer to stop it.

## Coming from SCU-LAN101

The project was called SCU-LAN101 until 2026-12-25. On a Pi with that version, run `tools/install-server.sh` as usual. The first time, it stops the `sculan101` service for good and brings over the settings in `tools/env.local.sh`, the dashboard's password and the Tapo account. The folder the repository is in can keep its name.

- To go back: `tools/from-old-name.sh --undo`. The old program and its settings are kept for that, in `~/.local/share/sculan101`, `~/.config/sculan101` and `~/.local/share/shackcat/old-name`.
- The Windows client must be updated too: an old client can't use the UDP link or narrow audio with a new server, or the other way round.
- The rules for shutting down from the dashboard and for keeping the log go on working under their old file names. Running `sudo tools/allow-shutdown.sh` and `sudo tools/log-storage.sh disk` again renames them.

## Keeping the log

Raspberry Pi OS keeps the system journal, and the server's log with it, **in memory only**, so every reboot loses it. That is how the record of the lost releases on 2026-12-20 went, at the reboot on 2026-12-22. Keep it on disk while testing, and switch back when you like:

| To | Run |
|---|---|
| Keep the log on disk (memory card or SSD), at most 50 MB | `sudo tools/log-storage.sh disk` |
| Back to memory only | `sudo tools/log-storage.sh memory` |
| See which is in use | `tools/log-storage.sh` |

Neither restarts the server. On disk, the journal goes out every 5 minutes (`SyncIntervalSec=5m`), and at once for critical messages. The kernel writes everything else within about 30 seconds anyway, so a transmission or fault is on disk well before you could look for it. Only a power cut in that half minute loses it.

**Writes:** the whole journal grew by about 65 kB an hour on 2026-12-24 (12 kB of text, mostly the server's audio reports), which comes to 1.5 MB a day. With the card's own overhead, assume up to 10 times that, so under about 20 MB a day. That is a small part of what the system writes anyway. With 50 MB the log holds roughly a month. Nothing depends on the card: on an SSD the same setting keeps it there.

## A spare memory card

To copy the running Pi onto another card, put that card in a USB reader on the Pi, with no other USB disk connected. Everything on it is erased.

1. `sudo tools/copy-card.sh` makes the copy and compares it.
2. `sudo tools/check-card.py` reads every file again from both cards, checks them against Debian's own checksums, and repairs the copy.

Shut the Pi down, then swap the cards. On 2026-12-16 the Pi moved this way from a 16 GB card from 2015, which had begun to give back wrong data without reporting an error.

## What isn't in the repository

- `tools/env.local.sh`, which step 5 recreates
- `~/.config/shackcat/tapo.env`, the Tapo account for PSU control, which step 6 recreates
- the dashboard's password, which is set again with a code from the log
- the SSH key that lets this Pi push to GitHub: make a new one, and remove the old one from the repository's deploy keys
- Claude Code, its sign-in, its Remote Control service and its project notes
- the desktop and remote desktop: `sudo apt install xfce4 xfce4-terminal dbus-x11 xrdp xorgxrdp firefox`
- anything in the user's own folders
