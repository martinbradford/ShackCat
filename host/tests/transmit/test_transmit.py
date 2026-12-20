"""Every way a transmission may start, must be refused, or must stop."""
from harness import *
import harness

start_radio()
start_server()
time.sleep(.5)
rig = Rig()
check('no audio: refused', rig.refused() and not transmitting(), last_event())
rig.unkey()

audio = Audio()
time.sleep(.6)
t = time.time()
check('keys with live audio, though the power was 100 W', rig.key(), edges(t)[:1])
time.sleep(.3)
check('radio says transmitting, at 5 W', transmitting() and status()['radio']['powerWatts'] == 5)
time.sleep(1)
t = time.time()
rig.unkey()
time.sleep(1.2)
check('normal release, after the audio tail', stopped_within(t, .8), edges(t))

t = time.time()
rig.key()
time.sleep(7)
e = edges(t)
check('6 s time limit', len(e) == 2 and 5.9 < e[1][0] < 6.3, e)
check('must release before trying again', rig.refused(), last_event())
rig.unkey()

check('then keys again', rig.key())
t = time.time()
audio.sending = False
time.sleep(1.5)
check('audio stalls: stops', stopped_within(t, 1.2), edges(t))
audio.sending = True
rig.unkey()
time.sleep(.6)

check('keys', rig.key())
t = time.time()
audio.close()
time.sleep(.5)
check('audio link drops: stops', stopped_within(t, .3), edges(t))
rig.unkey()

audio = Audio()
time.sleep(.6)
second = Audio()
check('second audio client refused', second.code == '409', second.code)

check('keys', rig.key())
other = Rig()
check('second program refused', other.refused(), last_event())
other.unkey()
time.sleep(.9)
check('second program cannot unkey it', transmitting())
other.close()
time.sleep(.2)
t = time.time()
rig.close()
time.sleep(.5)
check('CAT program disconnects: stops', stopped_within(t, .3), edges(t))
rig = Rig()

for name, order in (('power raised', 'PC=100'), ('mode changed', 'MD0=2')):
    check('keys', rig.key())
    t = time.time()
    control(order)
    time.sleep(1)
    check(name + ' during transmit: stops', stopped_within(t, .8), edges(t))
    rig.unkey()

# Every mode, as long as the radio takes its audio from the Pi and not from its microphone
refusals = []
for mode in '123456789ABCDEF':
    control('MD0=' + mode)
    if not rig.key():
        refusals.append((mode, last_event()))
    rig.unkey()
    time.sleep(.4)
check('every mode: keys', not refusals and not transmitting(), refusals)

wrong = []
t = time.time()
for modes, source, rear in (('12', 'EX010111', 'EX010112'), ('5D', 'EX010211', 'EX010213'), ('4B', 'EX010310', 'EX010312'), ('8ACF', 'EX010413', 'EX010414')):
    for mode in modes:
        control('MD0=' + mode)
        for menu, word in ((source, 'microphone'), (rear, 'REAR SELECT')):
            control(menu + '=0')
            if not rig.refused() or word not in last_event():
                wrong.append((mode, menu, last_event()))
            rig.unkey()
            control(menu + '=1')
check('a mode that would send the microphone: refused, never keyed', not wrong and not any('TX' in what for _, what in edges(t)), wrong)
control('MD0=C')

control('PC=100')
control('nopower')
t = time.time()
check('power limit not accepted: refused, never keyed',
      rig.refused() and not any('TX' in what for _, what in edges(t)), last_event())
rig.unkey()
control('ok')

check('keys', rig.key())
t = time.time()
post('/transmit/stop')
time.sleep(.2)
check('stop button: stops', stopped_within(t, .3), edges(t))
rig.unkey()
check('stays stopped', rig.refused(), last_event())
rig.unkey()
audio.close()
time.sleep(.3)
audio = Audio()
time.sleep(.6)

check('keys after reconnecting audio', rig.key())
control('stuck')
rig.unkey()
time.sleep(2)
check('radio ignores TX0: keeps trying, refuses to key', transmitting() and rig.refused(), last_event())
t = time.time()
control('ok')
time.sleep(1.5)
check('then stops when it can', not transmitting(), edges(t))
rig.unkey()

check('keys', rig.key())
control('dead')
time.sleep(3)
t = time.time()
control('ok')
time.sleep(1.5)
check('radio stops answering, returns: stopped', any('TX 0' in what for _, what in edges(t)), edges(t))
rig.unkey()
audio.close()
time.sleep(.3)

audio = Audio(own_address())
time.sleep(.6)
check('audio from another computer: refused', audio.code == '101' and rig.refused(), last_event())
rig.unkey()
audio.close()
time.sleep(.3)

audio = Audio()
time.sleep(.6)
check('keys', rig.key())
t = time.time()
harness.server.send_signal(signal.SIGTERM)
harness.server.wait(20)
check('server told to stop: stops', bool(edges(t)), (edges(t), 'exit %.1f s' % (time.time() - t)))

start_server()
rig = Rig()
audio = Audio()
time.sleep(.6)
check('keys', rig.key())
t = time.time()
harness.server.kill()
harness.server.wait()
time.sleep(1)
check('server crash leaves it keyed (expected, needs outside help)', not edges(t))
start_server()
check('restart releases it', not transmitting(), edges(t))
finish()
