"""The dashboard: the transmit lock, the password, and limiting or disconnecting computers."""
import re, stat
from harness import *
import harness

PASSWORD = 'correct horse battery'
cookie = None


def api(path, body=None, signed_in=True, headers=None):
    """Posts as the page does. Returns the HTTP status and the reply, and keeps a new session."""
    global cookie
    h = {'Content-Type': 'application/json', **(headers or {})}
    if signed_in and cookie:
        h['Cookie'] = cookie
    try:
        reply = urllib.request.urlopen(urllib.request.Request(
            BASE + '/api' + path, method='POST', data=json.dumps(body or {}).encode(), headers=h), timeout=15)
        if 'Set-Cookie' in reply.headers:
            cookie = reply.headers['Set-Cookie'].split(';')[0]
        return reply.status, reply.read().decode()
    except urllib.error.HTTPError as e:
        return e.code, e.read().decode()


def dashboard(signed_in=True):
    headers = {'Cookie': cookie} if signed_in and cookie else {}
    return json.load(urllib.request.urlopen(urllib.request.Request(BASE + '/api/dashboard', headers=headers), timeout=5))


def set_level(address, level):
    return api('/clients/level', {'address': address, 'level': level})[0]


def computer(address):
    return next((c for c in dashboard()['computers'] if c['address'] == address), None)


def purposes(address):
    found = computer(address)
    return sorted(c['purpose'] for c in found['connections']) if found else []


def closed(s):
    """Whether the server has ended this connection."""
    s.settimeout(2)
    try:
        while True:
            if not s.recv(65536):
                return True
    except (ConnectionError, BrokenPipeError):
        return True
    except TimeoutError:
        return False


# Stand-ins, so that the test can't shut down the real Pi.
os.makedirs(FOLDER + '/bin', exist_ok=True)
for program, text in (('systemctl', 'echo "$@" >> "%s/systemctl.log"' % FOLDER), ('busctl', 'cat "%s/can"' % FOLDER)):
    with open(FOLDER + '/bin/' + program, 'w') as f:
        f.write('#!/bin/sh\n' + text + '\n')
    os.chmod(FOLDER + '/bin/' + program, 0o755)
with open(FOLDER + '/can', 'w') as f:
    f.write('s "challenge"\n')
extra = dict(PATH=FOLDER + '/bin:' + os.environ['PATH'], SCULAN101_TX_ENABLE='0', INVOCATION_ID='test')

start_radio()
start_server(60, **extra)

# The password
guarded = ('/transmit/unlock', '/clients/level', '/server/restart', '/pi/shutdown', '/password', '/power/force-off',
           '/psu/off', '/psu/on')
answers = [api(path, {'address': '127.0.0.1', 'level': 'Blocked'})[0] for path in guarded]
check('without a password: all refused', answers == [401] * len(guarded), answers)
check('not signed in, set-up needed', not dashboard()['signedIn'] and dashboard()['setupNeeded'])
code = re.findall(r'setting one is (\w+)', open(FOLDER + '/server.log').read())[-1]
check('wrong set-up code: refused', api('/first-password', {'code': 'WRONG', 'password': PASSWORD})[0] == 403)
check('short password: refused', api('/first-password', {'code': code, 'password': 'short'})[0] == 403)
check('set-up code sets the password', api('/first-password', {'code': code, 'password': PASSWORD})[0] == 200 and dashboard()['signedIn'])
check('set-up code works only once', api('/first-password', {'code': code, 'password': 'another password'})[0] == 403)
saved = FOLDER + '/data/users.json'
check('saved for this user only, without the password',
      stat.S_IMODE(os.stat(saved).st_mode) == 0o600 and PASSWORD not in open(saved).read(), open(saved).read().split('\n')[2].strip())
good = cookie
cookie = None
check('wrong password: refused', api('/sign-in', {'password': 'wrong password'})[0] == 403)
check('a made-up session: refused', api('/transmit/unlock', signed_in=False, headers={'Cookie': 'sculan101=ABCD'})[0] == 401)
cookie = good
x = api('/transmit/unlock', headers={'Origin': 'http://evil.example'})
check('another web site: refused', x[0] == 403 and not status()['transmit']['enabled'], x)

# The lock
rig = Rig()
check('locked: audio refused', Audio().code == '423')
check('locked: keying refused', rig.refused(), last_event())
rig.unkey()
check('unlocks', api('/transmit/unlock')[0] == 200 and status()['transmit']['enabled'])
audio = Audio()
time.sleep(.6)
check('unlocked: audio accepted, and the same program can key', audio.code == '101' and rig.key(), last_event())
time.sleep(.3)
x = [api('/server/restart'), api('/pi/shutdown')]
check('no restart while transmitting', x[0] == (409, 'the radio is transmitting') and transmitting(), x[0])
t = time.time()
check('anyone can lock', api('/transmit/lock', signed_in=False)[0] == 200)
time.sleep(.3)
check('lock while transmitting: stops', stopped_within(t, .3), edges(t))
check('and refuses', rig.refused(), last_event())
rig.refused()
rig.unkey()
check('unlocks again', api('/transmit/unlock')[0] == 200)
check('keys again', rig.key(), last_event())
time.sleep(1)
rig.unkey()
time.sleep(1)
recent = dashboard()['transmissions']
check('recent transmissions, newest first', [r['refused'] for r in recent] == [False, True, False, True]
      and recent[0]['hertz'] == 14074000 and recent[0]['watts'] == 5 and .9 < recent[0]['seconds'] < 2
      and recent[0]['swr'] == 33 and recent[0]['audio'] > 20 and recent[1]['count'] == 2 and recent[2]['outcome'].startswith('stopped'),
      [(r['outcome'], r['count']) for r in recent])

# Receive only
listener = socket.create_connection(('127.0.0.1', WEB))
listener.sendall(('GET /audio HTTP/1.1\r\nHost: x\r\nConnection: Upgrade\r\nUpgrade: websocket\r\nSec-WebSocket-Version: 13\r\n'
                  'Sec-WebSocket-Key: dGhlIHNhbXBsZSBub25jZQ==\r\n\r\n').encode())
time.sleep(.3)
check('lists the three connections', purposes('127.0.0.1') == ['Radio control (Hamlib)', 'Receive audio', 'Transmit audio'],
      purposes('127.0.0.1'))
check('keys', rig.key())
t = time.time()
check('receive only', set_level('127.0.0.1', 'ReceiveOnly') == 200)
time.sleep(.5)
check('receive only while transmitting: stops', stopped_within(t, .4), edges(t))
check('loses only its transmit audio', purposes('127.0.0.1') == ['Radio control (Hamlib)', 'Receive audio'], purposes('127.0.0.1'))
check('transmit audio refused', Audio().code == '403')
check('keying refused', rig.refused(), last_event())
rig.unkey()
check('can still read and tune', rig.ask('f') == '14074000' and rig.ask('F 14075000') == 'RPRT 0')
rig.ask('F 14074000')
check('another computer is not affected', computer('127.0.0.1')['level'] == 'ReceiveOnly' and Audio(own_address()).code == '101')
time.sleep(.5)

# Disconnect
check('allow again', set_level('127.0.0.1', 'Full') == 200)
set_level(own_address(), 'Blocked')  # makes way for this computer's audio
time.sleep(.5)
audio = Audio()
time.sleep(.6)
check('keys', rig.key(), last_event())
t = time.time()
check('disconnect', set_level('127.0.0.1', 'Blocked') == 200)
time.sleep(.5)
check('disconnect while transmitting: stops', stopped_within(t, .4), edges(t))
check('every connection ended', closed(rig.socket) and closed(listener) and closed(audio.socket) and not purposes('127.0.0.1'))
check('radio control refused', closed(Rig().socket))
check('audio refused', Audio().code == '403')
check('radio power refused', post('/power/off')[0] == 403)
check('may still look, stop and lock', status()['radio']['radioOn'] and post('/transmit/stop')[0] == 200
      and api('/transmit/lock', signed_in=False)[0] == 200)
check('let back in', set_level('127.0.0.1', 'Full') == 200 and Rig().ask('f') == '14074000')
check('nonsense level refused', set_level('127.0.0.1', '7') == 400 and set_level('nobody', 'Full') == 400)

# Forcing the radio off, for someone who can't see it
api('/transmit/unlock')
rig = Rig()
audio = Audio()
time.sleep(.6)
check('keys', rig.key(), last_event())
control('stuck')
t = time.time()
x = api('/power/force-off')
for _ in range(40):  # the status lags: the server asks twice before deciding the radio is off
    time.sleep(.25)
    if not status()['radio']['radioOn']:
        break
check('force off while keyed and ignoring TX0: off', x[0] == 200 and not status()['radio']['radioOn'], x)
check('sent PS0 while it transmitted', any(what == 'PS0, TX 1' for _, what in edges(t)), edges(t))
check('and locked transmit', not status()['transmit']['enabled'])
x = api('/pi/shutdown')
check('no longer counts as transmitting', x[0] == 409 and 'allow-shutdown' in x[1], x)
control('off')
post('/power/on')
for _ in range(60):
    time.sleep(.25)
    if status()['radio']['radioOn']:
        break
check('switches on again', status()['radio']['radioOn'])
control('TX=0')  # it came back still keyed, as it ignored TX0
control('dead')
x = api('/power/force-off')
check('radio not answering: says it cannot tell', x[0] == 409 and "can't tell" in x[1], x)
time.sleep(1.5)  # lets the dead radio swallow the command
control('ok')
for _ in range(40):
    time.sleep(.25)
    if status()['radio']['radioOn']:
        break
rig.unkey()
audio.close()
rig.close()
check('unlocks after forcing off', api('/transmit/unlock')[0] == 200)

# PSU control: the test server has no Tapo settings, so it must refuse without touching the radio.
check('PSU not configured: shown', dashboard()['psu']['configured'] is False, dashboard()['psu'])
x = api('/psu/off', {'force': True})
check('PSU off not configured: refused', x[0] == 409 and 'not configured' in x[1], x)
x = api('/psu/on', {'radioToo': True})
check('PSU on not configured: refused', x[0] == 409 and 'not configured' in x[1], x)
check('and the radio was left alone', status()['radio']['radioOn'] and status()['transmit']['enabled'])

# Changing the password
old = cookie
check('wrong current password: refused', api('/password', {'oldPassword': 'nope', 'password': 'a new password'})[0] == 403)
check('changes the password', api('/password', {'oldPassword': PASSWORD, 'password': 'a new password'})[0] == 200)
check('other sessions signed out', api('/transmit/unlock', signed_in=False, headers={'Cookie': old})[0] == 401)
check('old password refused', api('/sign-in', {'password': PASSWORD}, signed_in=False)[0] == 403)
check('signs out', api('/sign-out')[0] == 200 and not dashboard()['signedIn'])
cookie = None
check('signs in with the new one', api('/sign-in', {'password': 'a new password'})[0] == 200 and dashboard()['signedIn'])

# Shutting down and restarting
x = api('/pi/shutdown')
check('shutdown not permitted yet: says what to do', x[0] == 409 and 'allow-shutdown' in x[1], x[1])
check('restart accepted', api('/server/restart')[0] == 200)
harness.server.wait(20)
check('server ended, for systemd to start again', harness.server.returncode == 0, harness.server.returncode)
with open(FOLDER + '/can', 'w') as f:
    f.write('s "yes"\n')
start_server(60, **extra)
check('restart signs everyone out and locks transmit', not dashboard()['signedIn'] and not status()['transmit']['enabled'])
check('the password survives', not dashboard()['setupNeeded'] and api('/sign-in', {'password': 'a new password'})[0] == 200)
check('shutdown', api('/pi/shutdown')[0] == 200 and open(FOLDER + '/systemctl.log').read() == '--no-ask-password poweroff\n')

# Guessing
cookie = None
x = [api('/sign-in', {'password': 'guess number %d' % i})[1] for i in range(6)]
check('five wrong guesses, then a wait', x[4] == 'wrong password' and 'wait' in x[5]
      and 'wait' in api('/sign-in', {'password': 'a new password'})[1], x[4:])
finish()
