"""Releases that used to go missing: a release on another connection from the computer that
keyed, as after its link broke and came back; dead connections noticed by keepalive; and the
short time limit, with the long one only while it is allowed from the dashboard."""
import re
from harness import *


class RawCat:
    """A program using the radio's own CAT language, from this computer or another address."""
    def __init__(self, host='127.0.0.1'):
        self.socket = socket.create_connection((host, RAW))
        self.socket.settimeout(5)

    def ask(self, command):
        """The answer, or '' if there is none. ID shows when the Pi has dealt with the command."""
        self.socket.sendall((command + 'ID;').encode())
        reply = b''
        while not reply.endswith(b'ID0681;'):
            reply += self.socket.recv(4096)
        return reply[:-7].decode()

    def close(self):
        self.socket.close()


cookie = None


def api(path, body=None):
    global cookie
    headers = {'Content-Type': 'application/json', **({'Cookie': cookie} if cookie else {})}
    try:
        reply = urllib.request.urlopen(urllib.request.Request(
            BASE + '/api' + path, method='POST', data=json.dumps(body or {}).encode(), headers=headers), timeout=15)
        if 'Set-Cookie' in reply.headers:
            cookie = reply.headers['Set-Cookie'].split(';')[0]
        return reply.status
    except urllib.error.HTTPError as e:
        return e.code


def keyed():
    return status()['transmit']['keyed']


def server_log():
    return open(FOLDER + '/server.log').read()


start_radio()
start_server(2, SCULAN101_TX_LONG_SECONDS='5', SCULAN101_DATA_FOLDER=FOLDER + '/release-data')  # its own password
audio = Audio()
time.sleep(.6)

# A release on another connection from the same computer
first = RawCat()
check('keys over raw CAT', first.ask('TX1;') == '' and keyed(), last_event())
second = RawCat()
t = time.time()
second.ask('TX0;')
time.sleep(.5)
check('a release on a new connection from the same computer stops it', stopped_within(t, .5), edges(t))
check('and is logged with its route', 'on another connection than the one that keyed (raw CAT)' in server_log())
first.close()
second.close()
time.sleep(.3)

rig = Rig()
check('keys over rigctl', rig.key(), last_event())
other = Rig()
t = time.time()
other.unkey()
time.sleep(.5)
check('rigctl: a release on a new connection stops it', stopped_within(t, .5), edges(t))
rig.close()
other.close()
time.sleep(.3)

# Another computer can't release someone else's transmission, but it is logged
first = RawCat()
check('keys again', first.ask('TX1;') == '' and keyed(), last_event())
stranger = RawCat(own_address())
stranger.ask('TX0;')
time.sleep(.3)
check('a release from another computer is ignored', keyed())
check('and logged', re.search(r'release from \S+ via raw CAT ignored', server_log()) is not None)
first.ask('TX0;')
time.sleep(.5)
check('the owner releases', not keyed())
stranger.close()

# Keepalive: the Pi probes quiet connections, and gives up on unanswered data
timers = subprocess.run(['ss', '-tnoH', 'state', 'established', '( sport = :%d or sport = :%d )' % (RAW, RIG)],
                        capture_output=True, text=True).stdout
check('raw CAT connections are watched by keepalive', 'keepalive' in timers, timers.strip())
first.close()

# The time limit: short, and long only while allowed
t = time.time()
first = RawCat()
first.ask('TX1;')
time.sleep(3)
check('short limit stops it', not keyed() and 'time limit of 2 s' in last_event(), last_event())
first.ask('TX0;')
check('allowing long needs the password', api('/transmit/long') == 401)
code = re.findall(r'setting one is (\w+)', server_log())[-1]
api('/first-password', {'code': code, 'password': 'correct horse battery'})
check('allowed with it', api('/transmit/long') == 200 and status()['transmit']['longAllowed']
      and status()['transmit']['maximumSeconds'] == 5)
first.ask('TX1;')
time.sleep(3.5)
check('long limit: still on after the short limit', keyed(), last_event())
time.sleep(2.5)
check('long limit stops it', not keyed() and 'time limit of 5 s' in last_event(), last_event())
first.ask('TX0;')
cookie = None
check('anyone can go back to the short limit', api('/transmit/short') == 200 and not status()['transmit']['longAllowed']
      and status()['transmit']['maximumSeconds'] == 2)
first.close()
audio.close()
finish()
