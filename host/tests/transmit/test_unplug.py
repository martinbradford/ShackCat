"""The radio's USB port vanishes while it transmits, as when its power is cut, and comes back
under another name, as the real one does. The server must stop, keep working, open the port
again through the same link (like /dev/serial/by-id), and confirm the release there."""
from harness import *
import harness

LINK = FOLDER + '/cat-link'


def point_link():
    try:
        os.remove(LINK)
    except OSError:
        pass
    os.symlink(open(FOLDER + '/port').read(), LINK)


def log_count(text):
    return open(FOLDER + '/server.log').read().count(text)


start_radio()
point_link()
start_server(SCULAN101_CAT_PORT=LINK)

rig = Rig()
audio = Audio()
time.sleep(.6)
check('keys', rig.key())
harness.radio.kill()
harness.radio.wait()
time.sleep(3)
check('stops keying when the port vanishes', not status()['transmit']['keyed'], status()['transmit'])
check('reports the radio off', not status()['radio']['radioOn'])
before = log_count('HAS NOT CONFIRMED')
time.sleep(3)
check('no flood of unconfirmed-release errors', log_count('HAS NOT CONFIRMED') - before <= 2,
      log_count('HAS NOT CONFIRMED') - before)
check('dashboard still answers', status() is not None)

# The radio returns, under a new name behind the same link.
start_radio()
point_link()
t = time.time()
came_back = False
for _ in range(60):
    time.sleep(.25)
    if status()['radio']['radioOn']:
        came_back = True
        break
check('opens the port again', came_back, round(time.time() - t, 1))
time.sleep(1)
check('sends TX0 to the radio that came back', 'TX0' in open(FOLDER + '/commands.log').read())
rig.unkey()
time.sleep(1)
check('keys again once released', rig.key(), last_event())
rig.unkey()
time.sleep(1)
check('released', not transmitting())
audio.close()
rig.close()
finish()
