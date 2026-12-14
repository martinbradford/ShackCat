"""Switching the radio on and off, and refusing to while it transmits."""
from harness import *


def wait_for_power(on):
    for _ in range(40):
        if status()['radio']['radioOn'] == on:
            return True
        time.sleep(.25)
    return False


start_radio()
start_server()
x = post('/power/on')
check('on when already on: refused', x[0] == 409, x)
x = post('/power/off', {'Origin': 'http://evil.example'})
check('foreign web page: refused', x[0] == 403 and status()['radio']['radioOn'], x)

rig = Rig()
audio = Audio()
time.sleep(.6)
check('keyed', rig.key())
x = post('/power/off')
time.sleep(.5)  # the status lags a little
check('off while transmitting: refused', x[0] == 409 and transmitting(), x)
rig.unkey()
time.sleep(1)
control('TX=2')
x = post('/power/off')
check('off while transmitting from the microphone: refused', x[0] == 409, x)
control('TX=0')

x = post('/power/off')
check('off', x[0] == 200 and wait_for_power(False), x)
x = post('/power/off')
check('off when off: refused', x[0] == 409, x)
check('key while off: refused', rig.refused(), last_event())
rig.unkey()
time.sleep(3)
x = post('/power/on')
check('on', x[0] == 200 and wait_for_power(True), x)
control('noff')
x = post('/power/off')
check('radio ignores off: reported', x[0] == 409, x)
time.sleep(1)
finish()
