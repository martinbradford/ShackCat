"""Only an FTdx101D may transmit. Any other radio can still be heard, read and tuned."""
from harness import *


class RawCat:
    """A program using the radio's own CAT language."""
    def __init__(self):
        self.socket = socket.create_connection(('127.0.0.1', RAW))
        self.socket.settimeout(5)

    def ask(self, command):
        """The answer, or '' if there is none. AI shows when the Pi has dealt with the command."""
        self.socket.sendall((command + 'AI;').encode())
        reply = b''
        while not reply.endswith(b'AI0;'):
            reply += self.socket.recv(4096)
        return reply[:-4].decode()


def commands_after(action):
    """Every command that reached the radio while doing something."""
    before = os.path.getsize(FOLDER + '/commands.log')
    action()
    with open(FOLDER + '/commands.log') as f:
        f.seek(before)
        return f.read().splitlines()


def refused_for_radio(identity):
    return rig.refused() and "this radio's ID is " + identity in last_event()


start_radio()
start_server()
rig, cat, audio = Rig(), RawCat(), Audio()
time.sleep(.6)
check('FTdx101D: keys', rig.key(), last_event())
time.sleep(.3)
check('and transmits', transmitting())
rig.unkey()
time.sleep(.6)
check('FTdx101D: a menu setting is passed on', cat.ask('EX0101111;') == '' and cat.ask('EX010111;') == 'EX0101111;')

# The menu answers stay as an FTdx101D's, so only the ID can be the reason to refuse
for identity in ('0682', '0800', '0761', '068', '06810'):
    control('ID=' + identity)
    wrong = []


    def try_every_mode():
        for mode in '123456789ABCDEF':
            control('MD0=' + mode)
            if not refused_for_radio(identity):
                wrong.append((mode, last_event()))
            rig.unkey()


    got = commands_after(try_every_mode)
    sent = [c for c in got if c.startswith('TX1') or (c.startswith('PC') and len(c) > 2)]
    check('ID ' + identity + ': refused in every mode, and never keyed', not wrong and not sent and not transmitting(), wrong or sent)

control('ID=0682')
got = commands_after(lambda: check('raw CAT: refused too', cat.ask('TX1;') == '?;', last_event()))
check('and TX1 never reached the radio', 'TX1' not in got)
cat.ask('TX0;')

got = commands_after(lambda: check('a menu setting: refused', cat.ask('EX0101111;') == '?;'))
check('and it never reached the radio', 'EX0101111' not in got, got)
check('reads a menu item', cat.ask('EX010111;') == 'EX0101111;')
check('reads and tunes', cat.ask('FA014075000;') == '' and cat.ask('FA;') == 'FA014075000;')
time.sleep(.5)
check('shows its status', status()['radio']['radioOn'] and status()['radio']['vfoA'] == 14075000)

control('dead')
check('no answer: refused', rig.refused() and not transmitting(), last_event())
rig.unkey()
control('ok')
control('MD0=C')
control('ID=0681')
time.sleep(1.5)
check('an FTdx101D again: keys', rig.key(), last_event())
t = time.time()
rig.unkey()
time.sleep(1.2)
check('and releases', stopped_within(t, .8), edges(t))
check('the radio was keyed only as expected', len([w for _, w in edges(0) if w.startswith('TX 1')]) == 2)
finish()
