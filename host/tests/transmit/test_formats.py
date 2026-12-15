"""Each audio format reaches the radio at the right pitch and level, and a mismatch reaches it not at all."""
from harness import *


def heard_by_radio(seconds=.5):
    """The tone's level, everything else, and the tone's pitch, as sent to the radio's sound device."""
    path = FOLDER + '/out.raw'
    time.sleep(.5)
    start = os.path.getsize(path) // 4 * 4
    time.sleep(seconds + .3)
    with open(path, 'rb') as f:
        f.seek(start)
        data = f.read(int(48000 * seconds) * 4)
    left = [v[0] for v in struct.iter_unpack('<hh', data)]
    right = [v[1] for v in struct.iter_unpack('<hh', data)]
    n = len(left)
    total = sum(v * v for v in left) * 2 / n

    # The buffer plays up to 0.05% fast or slow, so look either side of 1 kHz.
    best = (0, 0)
    for offset in range(-6, 7):
        step = 2 * math.pi * (1000 + offset / 10) / 48000
        c = sum(v * math.cos(step * i) for i, v in enumerate(left)) * 2 / n
        s = sum(v * math.sin(step * i) for i, v in enumerate(left)) * 2 / n
        best = max(best, (math.hypot(c, s), 1000 + offset / 10))
    return round(best[0]), round(math.sqrt(max(0, total - best[0] ** 2))), best[1], left == right


start_radio()
start_server(60)
rig = Rig()
for udp in (False, True):
    for small in (False, True):
        name = ('UDP' if udp else 'TCP') + (' narrow' if small else ' full')
        audio = Audio(udp=udp, small=small)
        check(name + ': accepted', audio.code == '101' and audio.accepted == small)
        time.sleep(.6)
        check(name + ': keys', rig.key(), last_event())
        level, rest, pitch, same = heard_by_radio()
        check(name + ': right pitch and level, on both channels', 7950 < level < 8050 and rest < 400 and same, (level, rest, pitch))
        check(name + ': no gaps', status()['transmitAudio']['gaps'] == 0)
        check(name + ': the Pi knows the format', status()['transmitAudio']['format'] == ('Narrow' if small else 'Full'))
        rig.unkey()
        time.sleep(.5)
        audio.close()
        time.sleep(.5)

for udp in (False, True):
    # Four times too fast, if it were played. An older Pi or client can't agree on the format.
    audio = Audio(udp=udp, small=True, modern=False)
    time.sleep(.6)
    check(('UDP' if udp else 'TCP') + ': narrow audio without agreeing on it can\'t transmit', rig.refused() and not transmitting(), last_event())
    rig.unkey()
    audio.close()
    time.sleep(6 if udp else .5)

audio = Audio(small=False, modern=True)
time.sleep(.6)
check('a new client with full stereo', audio.accepted and rig.key(), last_event())
rig.unkey()
audio.close()
check('the radio was keyed only as expected', len([w for _, w in edges(0) if w.startswith('TX 1')]) == 5)
finish()
