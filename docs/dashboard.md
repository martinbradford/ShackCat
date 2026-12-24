# Dashboard

Open `http://<the Pi's address>:8080` in a browser on the LAN or over the VPN. It works on a phone too.

| Anyone on the network | With the password |
|---|---|
| See the status of the radio, audio and Pi | Unlock transmit |
| See who is connected, and recent transmissions | Make a computer receive only, or disconnect it |
| Listen in the browser | Restart the server |
| Stop a transmission, or lock transmit | Shut down the Pi |
| Go back to the normal time limit | Allow long transmissions, for WSPR |
| Switch the radio off or on (not while it transmits) | Force the radio off, even while it transmits |
| See the state of the PSU's smart socket | Switch the PSU off or on (TP-Link Tapo smart sockets only, [if configured](psu-power-control.md)) |

## Setting it up

1. **Set the password.** Press **Set the password**. It asks for a code from the server's log, so that nobody else on the network can set it first:

   ```
   journalctl _SYSTEMD_USER_UNIT=sculan101.service | grep "setting one"
   ```

   Use the last code shown: each restart makes a new one until a password is set.
2. **Allow shutting down the Pi.** Run `sudo tools/allow-shutdown.sh` on the Pi once. The server notices within 30 seconds.

**Forgotten password:** delete `~/.local/share/sculan101/users.json` on the Pi, restart the server, and set it again with a new code.

## How it behaves

- **Transmit lock.** Unlocking lasts until someone locks it or the server restarts. After a restart the lock follows `SCULAN101_TX_ENABLE`.
- **Long transmissions.** Each transmission is stopped after `SCULAN101_TX_MAX_SECONDS` (20 s). **Allow 180 s (WSPR)** raises that to `SCULAN101_TX_LONG_SECONDS` until someone presses **Back to 20 s**, locks transmit, or the server restarts. Keep it off otherwise: a release that goes missing keeps the radio on air for the whole limit.
- **Receive only.** The computer keeps its receive audio and can still tune the radio, but can't transmit.
- **Disconnect.** The computer is kept out until **Let back in** is pressed, because the Windows client and WSJT-X reconnect by themselves. It can still see the dashboard.
- Both go by the computer's address and are forgotten when the server restarts.
- **Force radio off** is for when you can't see the radio: it locks transmit, then sends `TX0;PS0;` whatever the radio is doing, or the server believes it is doing. If the radio was answering and then stops, the server counts it as off, which also clears a release it was still waiting for, so Restart and Shut down work again. If the radio wasn't answering CAT, it says it can't tell; only cutting the mains power is certain then.
- **Power supply.** Off unless a TP-Link Tapo smart socket is configured: see [psu-power-control.md](psu-power-control.md). **PSU off** switches the radio off by CAT first, then cuts the socket; it is refused while the radio transmits unless you force it. If **Force radio off** can't confirm the radio is off, the page offers to cut the PSU as well.
- **Restart server** and **Shut down the Pi** are refused while the radio transmits. After a shutdown, the Pi's power must be switched off and on to start it again.
- Signing in lasts 12 hours after the last use, or until the server restarts. Five wrong passwords from one computer bring a one-minute wait.
- Recent transmissions are the last 50 since the server started. The log keeps all of them.

## Security

- The page uses plain HTTP, so on the LAN the password isn't encrypted on the way to the Pi. The VPN encrypts it. **Use a password that you don't use anywhere else**, and don't open the port to the internet.
- The Pi stores only a salted hash (PBKDF2), in a file that only its user can read.
- Audio and CAT connections have no login. Anyone on the network can listen and tune unless their computer is disconnected.

## Later: user accounts

`users.json` already holds a list of people, each with a role, although only an administrator exists so far. Accounts for other people, such as friends on the VPN, need:

- roles for listening only and for transmitting
- a sign-in for the Windows client and for CAT programs (Hamlib has none, so a CAT connection would take the permission of the person signed in from the same computer)
- `ClientList` taking each computer's permission from the account instead of from its address
