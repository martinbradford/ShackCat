# Setting up the Pi

How to build the Pi from a blank card. The server itself comes entirely from this repository. The list at the end says what doesn't.

1. Write **Raspberry Pi OS (64-bit)** to a card with Raspberry Pi Imager. Set the user name, password and host name there. This Pi runs the Debian 13 version, with the user in the `dialout` and `audio` groups, which is usual for the first user.
2. Connect the Pi by network cable, and the radio by USB.
3. Install Git (`sudo apt install git`) and the [.NET 10 SDK](https://learn.microsoft.com/dotnet/core/install/linux-scripted-manual). This Pi has the SDK in `~/.dotnet`.
4. Clone this repository.
5. Copy `tools/env.example.sh` to `tools/env.local.sh` and edit it:
   - `SCULAN101_CAT_PORT`: the name in `/dev/serial/by-id` that contains **`if00`**. Never use `if01`, which can key the radio.
   - `SCULAN101_AUDIO_DEVICE=hw:CARD=CODEC,DEV=0`
   - the transmit settings: see [transmit.md](transmit.md).
6. Run `tools/install-server.sh`. It builds the server, installs it and starts it. The first time, it may also ask you to run one command with `sudo`, so that the server starts with the Pi.
7. Open `http://<the Pi's address>:8080` to check the radio's frequency and sound.

Reserve the Pi's address in the router, so the clients can always find it.

## The service

`sculan101` runs under the user's own account. It starts with the Pi, restarts 2 seconds after a crash, and tells the radio to stop transmitting whenever the server ends.

| To | Run |
|---|---|
| Install a newer version | `tools/install-server.sh` |
| See whether it's running | `systemctl --user status sculan101` |
| Restart it | `systemctl --user restart sculan101` |
| Follow the log | `journalctl _SYSTEMD_USER_UNIT=sculan101.service -f` |

The program is in `~/.local/share/sculan101/server`, with the version before it in `server.previous`. It reads its settings from `tools/env.local.sh` at each start.

**Transmit is locked unless `SCULAN101_TX_ENABLE=1` is in `tools/env.local.sh`.** To unlock it only until the next reboot, put the setting in a drop-in under `/run`, which is emptied at each start:

```
mkdir -p $XDG_RUNTIME_DIR/systemd/user/sculan101.service.d
printf '[Service]\nEnvironment=SCULAN101_TX_ENABLE=1\n' > $XDG_RUNTIME_DIR/systemd/user/sculan101.service.d/transmit.conf
systemctl --user daemon-reload
systemctl --user restart sculan101
```

Cutting the Pi's power in the middle of a transmission leaves only the radio's own time-out timer to stop it.

## What isn't in the repository

- `tools/env.local.sh`, which step 5 recreates
- the SSH key that lets this Pi push to GitHub: make a new one, and remove the old one from the repository's deploy keys
- Claude Code, its sign-in, its Remote Control service and its project notes
- the desktop and remote desktop: `sudo apt install xfce4 xfce4-terminal dbus-x11 xrdp xorgxrdp firefox`
- anything in the user's own folders
