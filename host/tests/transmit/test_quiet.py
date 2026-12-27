"""The radio is left alone while nothing happens, so that its screen saver can start, and yet nothing is missed."""
from harness import *


def asked():
    with open(FOLDER + '/commands.log') as f:
        return f.read().splitlines()


def during(seconds, action=None):
    """What the radio is asked in the next seconds."""
    before = len(asked())
    if action:
        action()
    time.sleep(seconds)
    return asked()[before:]


def wait_for(test, seconds=5):
    """How long it took, or None."""
    t = time.time()
    while time.time() - t < seconds:
        if test():
            return round(time.time() - t, 2)
        time.sleep(.02)
    return None


def of_radio(name):
    return status()['radio'][name]


def settle():
    settled = wait_for(lambda: status()['cat']['quiet'], 8) is not None
    time.sleep(.3)  # for the round of questions that was under way
    return settled


class Raw:
    """A program on the raw CAT port, such as 101Cats."""
    def __init__(self, reports=False):
        self.socket = socket.create_connection(('127.0.0.1', RAW))
        self.heard = b''
        threading.Thread(target=self.listen, daemon=True).start()
        if reports:
            self.send('AI1;')

    def listen(self):
        try:
            while data := self.socket.recv(65536):
                self.heard += data
        except OSError:
            pass

    def send(self, text):
        self.socket.sendall(text.encode())

    def ask(self, question):
        before = len(self.heard)
        self.send(question)
        wait_for(lambda: self.heard.count(b';', before) >= question.count(';'), 2)
        return self.heard[before:].decode()

    def close(self):
        self.socket.close()


start_radio()
control('meter')
control('untold')
start_server(4)
check('settles after starting', settle())
x = during(20)
check('nothing connected: nothing asked in 20 s', x == [], x[:9])
x = [of_radio('meter') for _ in range(8) if not time.sleep(.3)]
check('the dashboard\'s S-meter still moves', len(set(x)) > 3, x)

cats = Raw(reports=True)
plain = Raw()
plain.ask('FA;FB;MD0;')
rig = Rig()
rig.ask('f'), rig.ask('m')
time.sleep(1)


def programs():
    for _ in range(20):
        answers.append((plain.ask('FA;'), plain.ask('FB;'), plain.ask('MD0;'), plain.ask('TX;'), cats.send('TX;'), rig.ask('f'), rig.ask('t')))
        time.sleep(.2)


answers = []
x = during(1, programs)
check('programs asking every 0.2 s: answered without the radio', x == []
      and set(answers) == {('FA014074000;', 'FB006999300;', 'MD0C;', 'TX0;', None, '14074000', '0')}, (x[:9], set(answers)))
check('101Cats gets the S-meter reports', cats.heard.count(b'RM0') > 20 and b'RM0' not in plain.heard)

control('FA=014075000')
x = wait_for(lambda: of_radio('vfoA') == 14075000)
check('tuned at the radio: dashboard, programs and Hamlib follow', x is not None and x < 1
      and plain.ask('FA;') == 'FA014075000;' and rig.ask('f') == '14075000' and b'FA014075000;' in cats.heard, x)
settle()
control('MD0=2')
control('PC=050')
x = wait_for(lambda: of_radio('mode') == 'USB' and of_radio('powerWatts') == 50)
check('mode and power changed at the radio: seen', x is not None and x < 1, x)
check('and then left alone again', settle() and during(5) == [])

wrong = []
for i in range(5):
    settle()
    hertz = 7010000 + i
    plain.ask('FA;')
    cats.send('FA%09d;' % hertz)
    time.sleep(.1)
    seen = (plain.ask('FA;'), rig.ask('f'), wait_for(lambda: of_radio('vfoA') == hertz, 1))
    if seen[:2] != ('FA%09d;' % hertz, str(hertz)) or seen[2] is None:
        wrong.append((hertz, seen))
check('tuned by a program, which the radio doesn\'t report: everybody follows', not wrong, wrong)
settle()
rig.ask('F 14074000')
check('tuned by Hamlib: the same', plain.ask('FA;') == 'FA014074000;' and wait_for(lambda: of_radio('vfoA') == 14074000, 1) is not None)
settle()
for x in ('AG0;', 'SH0;', 'NA0;', 'ST;', 'FT;', 'MD1;'):
    plain.ask(x)
got = []
x = during(.2, lambda: got.extend(plain.ask(q) for q in ('AG0;', 'SH0;', 'NA0;', 'ST;', 'FT;', 'MD1;')))
check('other settings are asked once and then remembered', x == [] and got == ['AG0045;', 'SH0017;', 'NA00;', 'ST0;', 'FT0;', 'MD1C;'], (x, got))
got = []
x = during(.2, lambda: got.extend(plain.ask(q) for q in ('SM0;', 'RM0;')))
check('the S-meter is answered from the reports', x == [] and got[0][:4] == 'SM01' and len(got[0]) == 7 and len(got[1]) == 10, (x, got))
plain.ask('EX030111;')
check('a question that isn\'t remembered goes to the radio', 'EX030111' in during(.2, lambda: plain.ask('EX030111;')))

cats.send('AI0;')
time.sleep(.3)
before = len(cats.heard)
x = during(3)
check('a program switches its reports off: the radio stays on them', x == [] and len(cats.heard) == before and settle(), x)
cats.send('AI1;')
time.sleep(.6)
check('and on again', len(cats.heard) > before)

# Transmitting
control('MD0=C')
settle()
control('TX=2')
x = wait_for(transmitting, 2)
check('keyed at the radio itself: seen', x is not None and x < 1 and plain.ask('TX;') == 'TX2;', x)
x = during(3)
check('and watched for as long as it lasts', x.count('TX') > 5, x.count('TX'))
control('TX=0')
check('and its end', wait_for(lambda: not transmitting(), 2) is not None)
audio = Audio()
settle()
time.sleep(.6)
t = time.time()
cats.send('TX1;')
check('keys after a quiet time', wait_for(transmitting, 2) is not None, last_event())
x = during(2)
check('the transmit checks go on as before', x.count('TX') > 6 and x.count('PC') > 6 and x.count('FT') > 2 and x.count('RM5') > 2,
      {name: x.count(name) for name in set(x)})
x = status()['radio']['meters']
check('with the transmit meters', x == {'power': 22, 'alc': 11, 'swr': 33}, x)
t = time.time()
cats.send('TX0;')
time.sleep(1)
check('releases', stopped_within(t, .9) and not transmitting(), edges(t))
check('and is left alone again', settle() and during(4) == [])
cats.send('TX1;')
wait_for(transmitting, 2)
t = time.time()
time.sleep(5)
check('the time limit still works', stopped_within(t, 4.5) and 'time limit' in last_event(), (edges(t), last_event()))
cats.send('TX0;')
settle()
cats.send('TX1;')
wait_for(transmitting, 2)
t = time.time()
control('PC=100')
time.sleep(1.5)
check('power turned up while transmitting: stops', stopped_within(t, 1.2), (edges(t), last_event()))
cats.send('TX0;')
audio.close()

# The radio goes away without a word
settle()
control('off')
x = wait_for(lambda: not of_radio('radioOn'), 10)
check('switched off at the radio: noticed', x is not None and x < 9, x)
plain.send('PS1;')
time.sleep(1.3)
plain.send('PS1;')
check('switches on again', wait_for(lambda: of_radio('radioOn'), 12) is not None)
check('and is left alone again, reports and all', settle() and during(5) == [])
control('forget')
before = status()['cat']['reminders']
x = wait_for(lambda: status()['cat']['reminders'] > before, 8)
check('it forgets to report: told again after 5 s', x is not None and 4 < x < 6, x)
time.sleep(1)
control('FB=007004000')
x = [wait_for(lambda: of_radio('vfoB') == 7004000, 1), settle(), during(5)]
check('and reports again', x[0] is not None and x[1:] == [True, []], x)
before = status()['cat']['reminders']
control('nometer')
time.sleep(3)
control('meter')
x = during(3)
check('a gap of 3 s in the reports: left alone, and noted', x == [] and status()['cat']['reminders'] == before
      and 2900 < status()['cat']['longestReportGapMs'] < 9000, (x, status()['cat']))
control('nometer')
x = during(24)
check('no S-meter reports: told again, but less and less often', settle() and 2 <= x.count('AI1') <= 3
      and x.count('AI') <= x.count('AI1') and set(x) <= {'AI1', 'AI', 'ID'}, x)
control('FB=007005000')
check('and changes are still seen', wait_for(lambda: of_radio('vfoB') == 7005000, 1) is not None)

stop_server()
idle = subprocess.Popen(['sleep', '600'], stdout=subprocess.PIPE)
pico = subprocess.Popen(['python3', HERE + '/../spectrum/fakepico.py', FOLDER + '/pico'], stdin=idle.stdout)
time.sleep(1)
start_server(4, SHACKCAT_PICO_PORT=FOLDER + '/pico')
settle()
x = during(30)
check('no S-meter reports, but the spectrum arrives: nothing asked in 30 s', x == [] and status()['spectrum']['framesPerSecond'] > 0, x)
x = during(35)
check('and told again once within 65 s', x == ['AI1'], x)
control('off')
pico.send_signal(signal.SIGSTOP)
x = wait_for(lambda: not of_radio('radioOn'), 10)
check('switched off, spectrum and all: noticed', x is not None and x < 9, x)
pico.kill()
idle.kill()
plain = Raw()
plain.send('PS1;')
time.sleep(1.3)
plain.send('PS1;')
wait_for(lambda: of_radio('radioOn'), 12)
settle()
stop_server()
time.sleep(.3)
check('stopping switches the reports off', asked()[-1] == 'AI0', asked()[-3:])
start_server(4, SHACKCAT_CAT_POLLING='1')
time.sleep(3)
x = during(3)
check('the setting brings the polling back', x.count('FA') > 6 and not status()['cat']['quiet'] and 'AI1' not in x, x.count('FA'))
finish()
