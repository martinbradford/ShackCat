# PSU power control (TP-Link Tapo smart sockets only)

The dashboard can switch the mains to the radio's power supply on and off, through a smart socket. **This works only with TP-Link Tapo smart sockets and strips**, which the server talks to directly on the LAN. It has been tried with one socket of a **P304M** strip. Other Tapo strips that use the same commands (such as the P300) should work but haven't been tried. Single Tapo plugs (P100, P105, P110) aren't supported yet: the code addresses one socket of a strip.

PSU control is **off unless it is configured**. Without the settings below, the dashboard shows "PSU control not configured" and nothing else changes. Everything else in SCU-LAN101 works without a smart socket.

## What it does

| Button | What happens |
|---|---|
| **PSU off** | Locks transmit, switches the radio off by CAT (`PS0;`), waits 5 seconds, then switches the socket off. Refused while the radio transmits, or if it won't switch off by CAT, and the page then offers to force it. |
| **PSU off, forced** | Locks transmit, sends `TX0;PS0;` whatever the radio is doing, waits half a second, then cuts the socket. For when the radio can't be seen, or doesn't answer CAT. |
| **PSU on** | Switches the socket on. With **and switch the radio on** ticked, it switches the radio on by CAT 5 seconds later. It never unlocks transmit. |
| **Force radio off** | As before. If CAT can't confirm the radio is off, the page offers to cut the PSU as well. |

All of them need the dashboard password. Only one switching runs at a time, and switches must be at least 10 seconds apart, except forcing the PSU off. The server reads the socket every 30 seconds and shows On, Off or "Can't reach the smart socket". Every switch, and every refusal, goes in the log with the computer that asked:

```
journalctl _SYSTEMD_USER_UNIT=sculan101.service | grep PSU
```

Only the one socket named in the settings is ever switched: never the whole strip, and never another socket or plug on the same account. Don't put the Pi, or the network equipment that reaches it, on that socket, or switching it off would cut you off from switching it back on.

## Setting it up

1. In the **Tapo app**, give the socket a name (for example `Radios`). Under **Me > Tapo Lab > Third-Party Compatibility**, turn compatibility **on**: newer Tapo firmware refuses local control without it.
2. Reserve the strip's address in the router, so that it doesn't change.
3. On the Pi, create a settings file that only your user can read. The Tapo password is your Tapo account's password, so keep it out of the repository and out of `tools/env.local.sh`:

   ```
   mkdir -p ~/.config/sculan101
   install -m 600 /dev/null ~/.config/sculan101/tapo.env
   nano ~/.config/sculan101/tapo.env
   ```

   with these four lines, filled in:

   ```
   SCULAN101_TAPO_USER=<Tapo account e-mail>
   SCULAN101_TAPO_PASSWORD=<Tapo account password>
   SCULAN101_TAPO_HOST=<strip's IP address>
   SCULAN101_TAPO_SOCKET=<socket name, as in the Tapo app>
   ```

   Check it with `ls -l ~/.config/sculan101/tapo.env`: it must show `-rw-------`.
4. Run `tools/install-server.sh` again. It adds `EnvironmentFile=-%h/.config/sculan101/tapo.env` to the service, so systemd reads the file at each start. (The service runs under your user, so the file belongs to your user rather than to root.)
5. Open the dashboard. The **Power supply** card should show the socket's name and state within 30 seconds. If it says it can't reach the socket, the error shown underneath says why: a wrong address, a wrong password, or Third-Party Compatibility left off.

To turn PSU control off again, delete the file (or empty it) and restart the server.

## How it works

`ScuLan101.Server` uses [TapoCSharp](https://github.com/martinbradford/tapo-csharp), a git submodule in `third_party/tapo-csharp`, which speaks Tapo's KLAP protocol over plain HTTP on the LAN. No cloud service is involved after the Tapo app's set-up. The library is used through a small wrapper:

- [`PowerSocket.cs`](../host/src/ScuLan101.Server/PowerSocket.cs): the `IPowerSocket` interface (read the state, switch on or off), and `TapoPowerSocket`, which implements it for one socket of a Tapo strip. It runs one request at a time, gives each 5 seconds, and after a failure logs in again and tries once more.
- [`PsuPowerService.cs`](../host/src/ScuLan101.Server/PsuPowerService.cs): the sequences above, the 10-second spacing, the polling and the state the dashboard shows. It knows nothing about Tapo.

The sequences are tested without hardware in `host/tests/ScuLan101.Server.Tests` (`dotnet test host/tests/ScuLan101.Server.Tests`).

### Adding another brand

Write a class that implements `IPowerSocket` for that device (Shelly, Kasa, a relay board, and so on): `IsOnAsync` reads the socket and throws if it can't; `SwitchAsync` switches it and throws if it can't. Make it safe to call from more than one thread, and give each request a short time-out. Then choose it in `Program.cs` from its own `SCULAN101_*` settings, documented in the README. Nothing in `PsuPowerService` or the dashboard needs to change.

## Not done yet

- **Live power reading.** The P304M measures each socket's power, but TapoCSharp doesn't expose the strip's per-socket energy calls yet (its `control_child` helper is private). Once it has a public method for `get_current_power`, the Power supply card can show the watts drawn.
- Single Tapo plugs, and other brands, as above.
