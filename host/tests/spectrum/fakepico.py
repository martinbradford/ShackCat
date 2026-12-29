"""A simulated Pico 2W on a pseudo-terminal, for trying the spectrum without a radio.

    fakepico.py [--serial] <link> [capture]

<link> becomes a symbolic link to the port. [capture] is a recording of the board's packets,
such as captures/acc-20261111-113822-mode2.bin from Colin MM5AGM's Yaesu_ACC_Spectrum, played
round and round. Without one it makes up a band, with Main's VFO moving 100 Hz every second.

With --serial it is on the serial link: it adds a CRC to each packet, and sends only while it
hears from the server once a second.

It obeys one word at a time on its standard input: frames (the start), noframes (the radio is on
but sends nothing), off (the radio is off)
and, on the serial link, damage (spoils one byte in each of the next 10 packets, then a run of noise).
"""
import os, random, select, struct, sys, time, tty, zlib

POINTS, SPAN_POINTS, CENTRE_POINT = 850, 791, 425
SPANS = (1000, 2000, 5000, 10000, 20000, 50000, 100000, 200000, 500000, 1000000)


def receiver(frame, levels_at, vfo_at, left_at, span_at, passband_at, vfo, span, carriers):
    """A receiver in Center, with a noise floor and steady carriers at the given frequencies."""
    levels = [random.randint(55, 75) for _ in range(POINTS)]
    for hz, level in carriers:
        point = round(CENTRE_POINT + (hz - vfo) * SPAN_POINTS / span)
        for i in range(max(0, point - 2), min(POINTS, point + 3)):
            levels[i] = max(levels[i], level - 25 * abs(i - point))
    frame[levels_at:levels_at + POINTS] = bytes(255 - v for v in levels)
    struct.pack_into('>I', frame, vfo_at, vfo)
    struct.pack_into('>I', frame, left_at, vfo - span // 2)
    struct.pack_into('>I', frame, passband_at, vfo + 1500)
    frame[span_at] = 1 << 6 | SPANS.index(span)


def audio(frame, at, tone):
    """An audio spectrum with a tone in a 3 kHz filter, and an oscilloscope trace."""
    levels = [254] + [random.randint(150, 180) if 5 < i < 150 else 10 for i in range(1, 200)]
    levels[tone // 20] = 230
    frame[at:at + 200] = bytes(255 - v for v in levels)
    frame[at + 200:at + 600] = bytes(v for _ in range(200) for v in (random.randint(150, 200), random.randint(50, 100)))


def made_up(number):
    frame = bytearray(4096)
    main = 14074000 + 100 * (number // 25 % 50)
    receiver(frame, 0, 3068, 3076, 3062, 3036, main, 20000, ((14070000, 180), (14075000, 220)))
    receiver(frame, POINTS, 3094, 3098, 3084, 3040, 7100000, 100000, ((7130000, 200),))
    audio(frame, 1700, 1000)
    audio(frame, 2300, 1500)
    frame[3056] = 4 | 2 << 3 | 1 << 5       # 100 ms, oscilloscope attenuator 2, spectrum attenuator 1
    return bytes(frame)


def recorded(path):
    data, at, frames = open(path, 'rb').read(), 0, []
    while (at := data.find(b'YA', at)) >= 0 and at + 8 <= len(data):
        length = struct.unpack_from('<H', data, at + 4)[0]
        if data[at + 2:at + 3] == b'F' and length == 4096 and at + 8 + length <= len(data):
            frames.append(data[at + 8:at + 8 + length])
            at += 8 + length
        else:
            at += 2
    return frames


def main():
    arguments = sys.argv[1:]
    serial = '--serial' in arguments
    if serial:
        arguments.remove('--serial')
    link = arguments[0]
    frames = recorded(arguments[1]) if len(arguments) > 1 else None
    master, slave = os.openpty()
    tty.setraw(slave)
    os.set_blocking(master, False)
    if os.path.islink(link):
        os.remove(link)
    os.symlink(os.ttyname(slave), link)

    state, sequence, number, beats = 'frames', 0, 0, 0
    heard, damage = 0, 0

    def packet(kind, payload):
        nonlocal sequence, damage
        data = b'YA' + kind + (b'\x80' if serial else b'\0') + struct.pack('<HH', len(payload), sequence & 0xFFFF) + payload
        sequence += 1
        if serial:
            if time.time() - heard > 3:
                return
            data += struct.pack('<I', zlib.crc32(data))
            if damage:
                damage -= 1
                spoilt = bytearray(data)
                spoilt[random.randrange(len(data))] ^= 1 << random.randrange(8)
                data = bytes(spoilt) + (b'' if damage else os.urandom(3000) + b'YAF\x80\0\x10' + os.urandom(200))
        until = time.time() + 0.5
        while data and time.time() < until:     # a pseudo-terminal holds only 4 KB
            try:
                data = data[os.write(master, data):]
            except BlockingIOError:
                time.sleep(0.001)

    started, inputs = time.time(), [sys.stdin]
    for tick in range(1 << 62):
        time.sleep(max(0, started + tick * 0.04 - time.time()))
        if inputs and select.select(inputs, [], [], 0)[0]:
            word = sys.stdin.readline()
            if not word:
                inputs = []
            if word.strip() == 'damage':
                damage = 10
            else:
                state = word.strip() or state
        try:
            if b'k' in os.read(master, 4096):
                heard = time.time()
        except BlockingIOError:
            pass
        if state != 'off' and tick % 25 == 0:
            beats += 1
        if state == 'frames':
            packet(b'F', frames[number % len(frames)] if frames else made_up(number))
            number += 1
        if tick % 125 == 10:
            packet(b'T', b'ACC pipe: version 0.1.0, SPI mode 2, frames %d, bytes %d, cut short 0, not sent 0, DATA1 0, '
                   b'up %d s, heartbeats %d linked, edges/s CS 25 CLOCK 819200 DATA2 150000 DATA1 0'
                   % (number, number * 4096, tick // 25, beats))


main()
