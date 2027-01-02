# ShackCat over Wi-Fi

**Use a network cable to the Pi if you possibly can.** Wi-Fi can work well, but how well depends on your signal, your router and your neighbours, and nobody can promise you a result. Try yours before you buy the rest of the parts.

ShackCat needs no special settings for Wi-Fi. The server listens on every network connection the Pi has. If the cable and Wi-Fi are both connected, the Pi uses the cable.

## What to expect

Speed is rarely the problem: one receiver's audio needs 0.5 to 1.6 Mbit/s. The problem is **pauses**. Wi-Fi is calm for minutes, then stops for a tenth of a second or more. The client's buffer covers a pause only if it holds more sound than the pause lasts, and a bigger buffer means more delay. FT8 tolerates that. Conversation and CW are less comfortable.

## One measured example: a good case

Measured on 2027-01-02, receive only, with Wi-Fi at **both** ends:

- **Pi:** a Pi 4B on 5 GHz, about ten feet from the main unit of a mesh system, the one wired to the internet router. Signal -46 dBm, which is very strong. Wi-Fi power saving on, as Raspberry Pi OS sets it.
- **PC:** a laptop on the same Wi-Fi, running 101Cats with the UDP link, Narrow quality and an automatic buffer with a 190 ms minimum.

| | Result |
|---|---|
| Time | 35 minutes |
| Breaks in the sound | 2, together 110 ms |
| Packets lost | 2 of 426,000, both repaired |
| Longest pause | 234 ms |
| Buffer that would have avoided both breaks | about 240 ms |
| Traffic from the Pi, with audio, spectrum and CAT | about 3 Mbit/s |
| Router's answer to the Pi, typical | 1.8 ms (0.2 ms by cable) |
| Router's answer to the Pi, longest | 124 ms (0.3 ms by cable, over a much shorter time) |

During the run WSJT-X decoded a busy 40 m FT8 band, down to -25 dB, with most DT values at 0.5 to 0.6 s. No spectrum rows were lost between the Pico and the Pi.

Not measured: transmitting with the Pi on Wi-Fi, a weak signal, the 2.4 GHz band, Full quality, or a busy neighbourhood. Expect worse in any of them.

**Regular pauses from the Pi itself.** About every 5 minutes the Pi looked for other access points, and for 3 or 4 seconds its network delay rose to 90 to 135 ms. The times matched its record of scans. A 190 ms buffer covered these. The two breaks came at other times, and their cause isn't known.

## Try your Wi-Fi first

Do this before you buy the radio cable parts and the Pico.

### 1. With a laptop, where the ShackCat would live

Find the router's address, then run this for half an hour (Windows):

```
ping -n 1800 <router's address>
```

Look at **Lost** and **Maximum** at the end.

### 2. With only the Pi

Put the Pi where it would live, on Wi-Fi with no cable, and ping the PC you would listen on. Windows may need to be told to answer pings.

```
ping -i 0.2 -w 1800 <PC's address>
```

Look at the packet loss and the **max** figure.

### Reading the result

| Longest reply | What it suggests |
|---|---|
| Under 100 ms | Good. A 100 to 150 ms buffer may do |
| 100 to 250 ms | Usable, as in the example above. Set the client's **Minimum** to the longest reply plus about 30 ms |
| 250 to 500 ms, now and then | Receiving and FT8 should be possible, with a noticeable delay |
| Over 500 ms, or more than about 1% lost | Use a cable. The automatic buffer stops at 500 ms |

These limits are our judgement, not measurements of other people's networks. Pings are also only samples, and can miss short pauses. Repeat the test in the evening, when the neighbours are busy.

## If the result is poor

- Move the Pi closer to the main router or mesh unit, and use 5 GHz if it reaches.
- Run a short cable from the Pi to a nearby mesh unit that has a network socket. The Pi then has no Wi-Fi of its own, though the mesh still does. We haven't tried this.
- In the client, choose the **UDP** link and **Narrow** quality, and raise **Minimum**.
