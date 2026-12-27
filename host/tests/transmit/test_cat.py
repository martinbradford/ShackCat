"""Raw Yaesu CAT: answers go to the program that asked, and nothing gets round the transmit rules."""
import re
from harness import *


class RawCat:
    """A program using the radio's own CAT language."""
    def __init__(self):
        self.socket = socket.create_connection(('127.0.0.1', RAW))
        self.socket.settimeout(5)

    def ask(self, command):
        """The answer, or '' if there is none. ID shows when the Pi has dealt with the command."""
        self.socket.sendall((command + 'ID;').encode())
        reply = b''
        while not reply.endswith(b'ID0681;'):
            reply += self.socket.recv(4096)
        return reply[:-7].decode()

    def hear(self, seconds=.5):
        """Everything that arrives without asking."""
        heard = b''
        until = time.time() + seconds
        while time.time() < until:
            self.socket.settimeout(max(.01, until - time.time()))
            try:
                heard += self.socket.recv(65536)
            except TimeoutError:
                break
        self.socket.settimeout(5)
        return heard.decode()

    def close(self):
        self.socket.close()


def commands_after(action):
    """What reached the radio while doing something, without the Pi's own polling."""
    before = os.path.getsize(FOLDER + '/commands.log')
    action()
    with open(FOLDER + '/commands.log') as f:
        f.seek(before)
        return [c for c in f.read().splitlines() if c not in ('FA', 'FB', 'MD0', 'SM0', 'TX', 'PC', 'ID', 'RM4', 'RM5', 'RM6', 'AI')]


def wait_for_power(on):
    for _ in range(40):
        if status()['radio']['radioOn'] == on:
            return True
        time.sleep(.25)
    return False


start_radio()
start_server(60)
cat = RawCat()
check('asks', cat.ask('FA;') == 'FA014074000;' and cat.ask('AG0;') == 'AG0045;' and cat.ask('KM1;') == 'KM1CQ TEST;')
check('ID alone', cat.ask('') == '')
check('several at once, in order', cat.ask('FA;FB;MD0;') == 'FA014074000;FB006999300;MD0C;')
check('sets, with no answer', cat.ask('AG0060;') == '' and cat.ask('AG0;') == 'AG0060;')
check('small letters in the name', cat.ask('fa014075000;') == '' and cat.ask('fa;') == 'FA014075000;')
check('keeps small letters in a text', cat.ask('KM1cq test;') == '' and cat.ask('KM1;') == 'KM1cq test;')
cat.ask('FA014074000;')
check('a command in pieces', [cat.socket.sendall(x) or time.sleep(.1) for x in (b'A', b'G0', b';')] and cat.ask('') == 'AG0060;')
check('unknown command: refused as the radio does', cat.ask('ZZ1;') == '?;')
check('the radio itself refuses: passed on', cat.ask('EX010101;') == '?;')
check('menu item', cat.ask('EX030111;') == 'EX0301113;')

dangerous = ['MX1', 'VX1', 'AC002', 'AC012', 'KY1', 'KY6', 'EN01', 'PB01', 'PB011', 'TX2', 'TX11', 'AI2', 'mx1', ' MX1', '\r\nMX1',
             'EX0301110', 'EX0301130', 'EX03011800', 'EX0101141', 'EX0201152', 'EX050303', 'EX0503031', 'EX050206', 'EX050207',
             'M', '', 'FA01407\x004000', 'KM1' + 'X' * 100]
answers = []
got = commands_after(lambda: answers.extend(cat.ask(c + ';') for c in dangerous))
check('could transmit, cut the link or reset: refused', answers == ['?;'] * len(dangerous), [d for d, a in zip(dangerous, answers) if a != '?;'])
check('and nothing of it reached the radio', got == [], got)
check('switching those off is allowed', cat.ask('MX0;VX0;AC000;AI0;PB00;') == '' and cat.ask('AI;') == 'AI0;')

# Two programs at once, and Hamlib beside them
other, rig, mixed = RawCat(), Rig(), []


def hammer(program, question, answer):
    for _ in range(150):
        if program.ask(question) != answer:
            mixed.append(question)


threads = [threading.Thread(target=hammer, args=x) for x in ((cat, 'FB;', 'FB006999300;'), (other, 'AG0;', 'AG0060;'))]
t = time.time()
for x in threads:
    x.start()
for _ in range(30):
    if rig.ask('f') != '14074000':
        mixed.append('hamlib')
for x in threads:
    x.join()
check('three programs at once: every answer to the right one', not mixed, '%d wrong, %.0f ms each' % (len(mixed), (time.time() - t) * 1000 / 150))
check('the status kept working', status()['radio']['radioOn'])

# Auto Information
def radio_ai():
    with open(FOLDER + '/commands.log') as f:
        return [c for c in f.read().splitlines() if c in ('AI0', 'AI1')][-1]


control('AG0=070')
check('no reports unless asked for', cat.hear() == '' and other.hear() == '' and radio_ai() == ('AI0' if POLLING else 'AI1'))
check('asks for reports', cat.ask('AI1;') == '' and cat.ask('AI;') == 'AI1;' and other.ask('AI;') == 'AI0;')
time.sleep(.3)
control('AG0=071')
control('FA=014076000')
x = cat.hear()
check('reports changes made at the radio', x == 'AG0071;FA014076000;', x)
check('only to the program that asked', other.hear(.2) == '')
other.ask('AG0072;')
x = cat.hear()
check('reports changes made by another program', x == 'AG0072;' and other.hear(.2) == '', x)
rig.ask('F 14074000')
x = cat.hear()
check('and by Hamlib', x == 'FA014074000;', x)
other.ask('AI1;')
control('spin 400')
x, y = cat.hear(3), other.hear(.5)
wanted = ''.join('FB%09d;' % (7000000 + i) for i in range(400))
check('fast tuning: every report, in order, to both', x == wanted and y == wanted, (len(x), len(y)))
mixed.clear()
threads = [threading.Thread(target=control, args=('spin 600',)), threading.Thread(target=hammer, args=(RawCat(), 'AG0;', 'AG0072;'))]
for x in threads:
    x.start()
wrong = sum(rig.ask('f') != '14074000' for _ in range(40))
for x in threads:
    x.join()
x = re.findall(r'[^;]+;', cat.hear(5))
check('answers stay right during fast tuning', not mixed and not wrong, (mixed[:3], wrong))
check('and the last report is the newest', x[-1] == 'FB007000599;' and len(x) == 600 and status()['radio']['vfoB'] == 7000599, (len(x), x[-1]))
other.hear(.5)
other.ask('AI0;')
control('AG0=060')
check('each program switches its own off', other.hear() == '' and cat.hear(.2) == 'AG0060;')
cat.close()
time.sleep(.5)
check('the radio stops when nobody wants them, unless the Pi does', radio_ai() == ('AI0' if POLLING else 'AI1'))
cat = RawCat()
watcher = RawCat()  # keeps the radio reporting during everything below
watcher.ask('AI1;')
control('FB=006999300')

# Transmitting, with reports on
check('no audio: keying refused', cat.ask('TX1;') == '?;' and not transmitting(), last_event())
cat.ask('TX0;')
audio = Audio()
time.sleep(.6)
t = time.time()
check('keys', cat.ask('TX1;') == '' and cat.ask('TX;') == 'TX1;', last_event())
check('at the power limit', edges(t) and edges(t)[0][1] == 'TX 1 power 005', edges(t))
check('another program sees it', other.ask('TX;') == 'TX1;' and other.ask('FA;') == 'FA014074000;')
check('another program cannot key it', other.ask('TX1;') == '?;' and (time.sleep(.3) or transmitting()))
check('but can release it, from the same computer', other.ask('TX0;') == '' and (time.sleep(.9) or not transmitting()))
check('keys again', cat.ask('TX1;') == '' and (time.sleep(.3) or transmitting()), last_event())
changes = ['FA007074000', 'MD02', 'AN02', 'BS05', 'ST1', 'FT2', 'SV', 'PC050', 'PS0', 'EX0304010100']
answers = []
got = commands_after(lambda: answers.extend(cat.ask(c + ';') for c in changes))
check('no retuning, mode, antenna or power changes while transmitting', answers == ['?;'] * len(changes)
      and not [c for c in got if c[:2] in ('FA', 'AN', 'BS', 'SV', 'PS', 'EX') or c in ('ST1', 'FT2', 'MD02', 'PC050')], answers)
check('volume may change', cat.ask('AG0050;') == '' and cat.ask('AG0;') == 'AG0050;' and transmitting())
flood = RawCat()
flood.socket.sendall(b'FB;' * 3000)
time.sleep(.3)
late = RawCat()
check('a flood from another program: others can still connect', late.ask('FA;') == 'FA014074000;')
late.close()
t = time.time()
post('/transmit/stop')
time.sleep(.3)
check('a flood from another program: still stops at once', stopped_within(t, .3), edges(t))
flood.close()
cat.ask('TX0;')
audio.close()
time.sleep(.3)
audio = Audio()
time.sleep(.6)

check('keys again', cat.ask('TX1;') == '')
time.sleep(.5)
t = time.time()
x = cat.ask('TX0;FA014080000;FA;')
check('retuning straight after release waits for the last audio', x == 'FA014080000;' and stopped_within(t, .8), (x, edges(t)))
cat.ask('FA014074000;')
check('keys again', cat.ask('TX1;') == '')
t = time.time()
cat.close()
time.sleep(.5)
check('program disconnects: stops', stopped_within(t, .3), edges(t))
cat = RawCat()

x = re.findall(r'TX.;', watcher.hear(.3))
check('reports transmitting too', x == ['TX1;', 'TX0;'] * 4, x)  # with the release by another program

# The radio loses a command now and then
control('lossy')
x = [a for a in (cat.ask('FA;FB;') for _ in range(300)) if a != 'FA014074000;FB006999300;']
check('a radio that loses some commands: every question answered', not x, x[:3])
check('a refused question still is', cat.ask('ZZ;') == '?;')
cat.ask('TX1;')
t = time.time()
time.sleep(8)
check('and doesn\'t end a transmission', transmitting() and not edges(t), (edges(t), last_event()))
cat.ask('TX0;')
time.sleep(1)
control('ok')
watcher.hear(.2)

# Split, with the sub band in another mode
control('FT=1')
control('MD1=2')
control('EX010111=0')
check('transmitter on the sub band in USB, set to the microphone: refused', cat.ask('TX1;') == '?;', last_event())
cat.ask('TX0;')
control('EX010111=1')
control('MD1=C')
check('both bands take the Pi\'s audio: keys', cat.ask('TX1;') == '', last_event())
t = time.time()
control('MD1=2')
time.sleep(1)
check('sub band mode changed while transmitting: stops', stopped_within(t, .8), edges(t))
cat.ask('TX0;')
control('FT=0')

# Power
check('switches off, and then nothing answers', cat.socket.sendall(b'PS0;') is None and wait_for_power(False))
cat.socket.sendall(b'FA;')
cat.socket.settimeout(1)
try:
    silent = cat.socket.recv(10) == b''
except TimeoutError:
    silent = True
check('silent while off', silent)
cat.socket.settimeout(8)
cat.socket.sendall(b'PS1;')
time.sleep(1.3)
cat.socket.sendall(b'PS1;')
check('switches on with the manual\'s double command', wait_for_power(True) and cat.ask('FA;') == 'FA014074000;')
time.sleep(.5)
watcher.hear(.1)
control('AG0=033')
x = watcher.hear()
check('reports start again after the radio was off', x == 'AG0033;', x)

# A browser that was tricked into posting here
web = socket.create_connection(('127.0.0.1', RAW))
got = commands_after(lambda: web.sendall(b'POST / HTTP/1.1\r\nHost: x;FA007000000;\r\n\r\nFA007000000;') or time.sleep(.5))
web.settimeout(2)
try:
    ended = web.recv(10) == b''
except ConnectionError:
    ended = True
check('hangs up on a web request', ended and 'FA007000000' not in got, got)
check('the radio was never keyed except as expected', sum('TX 1' in what for _, what in radio_log()) == 6, radio_log())
finish()
