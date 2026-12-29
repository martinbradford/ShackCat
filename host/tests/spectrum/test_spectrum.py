"""The spectrum feed, from a simulated Pico to a viewer. Run it with run.sh, over USB or the serial link."""
import atexit, base64, json, os, socket, struct, subprocess, time, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
FOLDER, DOTNET = os.environ['TEST_FOLDER'], os.environ['TEST_DOTNET']
SERIAL = os.environ.get('TEST_LINK') == 'serial'
PORTS = 10 if SERIAL else 0     # so that both can be tested at once
WEB = 18081 + PORTS
results, running = [], []


@atexit.register
def leave_nothing_running():
    for process in running:
        if process.poll() is None:
            process.kill()


def check(name, passed, detail=''):
    results.append(bool(passed))
    print('ok  ' if passed else 'FAIL', name, detail, flush=True)


def plug_in():
    pico = subprocess.Popen(['python3', HERE + '/fakepico.py'] + ['--serial'] * SERIAL + [FOLDER + '/pico'], stdin=subprocess.PIPE, text=True)
    running.append(pico)
    return pico


def tell(pico, word):
    pico.stdin.write(word + '\n')
    pico.stdin.flush()


def state():
    return json.load(urllib.request.urlopen('http://127.0.0.1:%d/status' % WEB, timeout=3))['spectrum']


def wait_for(text, seconds):
    until = time.time() + seconds
    while time.time() < until:
        if text in state()['message']:
            return True
        time.sleep(.2)
    return False


class Viewer:
    """Just enough of a WebSocket client to read what the server sends."""
    def __init__(self, query='', origin=None):
        self.socket = socket.create_connection(('127.0.0.1', WEB))
        self.socket.settimeout(5)
        self.file = self.socket.makefile('rb')
        key = base64.b64encode(os.urandom(16)).decode()
        self.socket.sendall(('GET /spectrum-data%s HTTP/1.1\r\nHost: 127.0.0.1:%d\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n'
                             'Sec-WebSocket-Key: %s\r\nSec-WebSocket-Version: 13\r\n%s\r\n'
                             % (query, WEB, key, 'Origin: %s\r\n' % origin if origin else '')).encode())
        self.code = int(self.file.readline().split()[1])
        while self.file.readline() not in (b'\r\n', b''):
            pass

    def read(self):
        """The next message: a row, or the state of the link."""
        first, length = self.file.read(2)
        if length == 126:
            length = struct.unpack('>H', self.file.read(2))[0]
        data = self.file.read(length)
        if first & 15 == 1:
            return json.loads(data)
        if data[0] in (2, 3):
            kind, sub, attenuator, setting, sequence, count, _, step = struct.unpack_from('<4BI3H', data)
            return dict(kind=kind, sub=sub, attenuator=attenuator, setting=setting, sequence=sequence, count=count, step=step, data=data[16:])
        names = ('version', 'sub', 'tuned', 'placement', 'sequence', 'vfo', 'centre', 'span', 'passband',
                 'points', 'spanPoints', 'centrePoint')
        row = dict(zip(names, struct.unpack_from('<4B5I3H', data)))
        row['levels'] = data[32:]
        return row

    def rows(self, seconds):
        until, rows = time.time() + seconds, []
        while time.time() < until:
            message = self.read()
            if 'version' in message:
                rows.append(message)
        return rows

    def everything(self, seconds):
        """Rows of every kind, but no states of the link."""
        until, rows = time.time() + seconds, []
        while time.time() < until:
            message = self.read()
            if 'sequence' in message:
                rows.append(message)
        return rows

    def acknowledge(self, count):
        """Says how many rows have come: a masked binary message, with a mask of zeros."""
        self.socket.sendall(b'\x82\x84' + bytes(4) + struct.pack('<I', count))

    def close(self):
        self.socket.close()


def frequency(row, point):
    return row['centre'] + (point - row['centrePoint']) * row['span'] / row['spanPoints']


env = {k: v for k, v in os.environ.items() if not k.startswith('SHACKCAT_')}
env.update(DOTNET_ROOT=os.path.dirname(os.path.realpath(DOTNET)), LD_PRELOAD=FOLDER + '/shim.so', SHACKCAT_PICO_PORT=FOLDER + '/pico',
           SHACKCAT_WEB_PORT=str(WEB), SHACKCAT_RIGCTL_PORT=str(14632 + PORTS), SHACKCAT_RAW_CAT_PORT=str(14634 + PORTS), SHACKCAT_DATA_FOLDER=FOLDER + '/data',
           SHACKCAT_PICO_LINK='serial' if SERIAL else 'usb')
server = subprocess.Popen([DOTNET, FOLDER + '/server/ShackCat.Server.dll'], env=env, stdout=open(FOLDER + '/server.log', 'w'), stderr=subprocess.STDOUT)
running.append(server)
for _ in range(80):
    time.sleep(.25)
    try:
        state()
        break
    except OSError:
        pass

check('starts without a Pico', wait_for("isn't connected", 5) and not state()['picoConnected'], state()['message'])
pico = plug_in()
check('finds the Pico when it is plugged in', wait_for('receiving', 10))
time.sleep(1.5)

viewer = Viewer()
first = viewer.read()
check('a viewer first gets the state of the link', first.get('picoConnected') is True, first)
viewer.rows(.5)
rows = viewer.rows(4)
main, sub = [r for r in rows if not r['sub']], [r for r in rows if r['sub']]
check('about 25 rows a second for each receiver', 95 <= len(main) <= 105 and abs(len(main) - len(sub)) <= 1, (len(main), len(sub)))
check('no row missing', all(b['sequence'] - a['sequence'] == 1 for a, b in zip(main, main[1:])))
check('850 points, tuned and in Center', all(r['version'] == 1 and r['points'] == len(r['levels']) == 850 and r['tuned'] and r['placement'] == 1 for r in rows))
check('frequencies', all(r['span'] == 20000 and r['centre'] == r['vfo'] and r['passband'] == r['vfo'] + 1500 for r in main)
      and all(r['vfo'] == 7100000 and r['span'] == 100000 for r in sub))
check('the VFO moves', len({r['vfo'] for r in main}) >= 4)
errors = [abs(frequency(r, r['levels'].index(max(r['levels']))) - 14075000) for r in main]
check('a carrier stays on its frequency while the VFO moves', max(errors) < 20, 'within %.0f Hz' % max(errors))
check('levels are the right way up', all(max(r['levels']) == 220 and min(r['levels']) >= 55 for r in main))
viewer.close()

viewer = Viewer('?receiver=main&every=5')
rows = viewer.rows(4)
check('one receiver, 5 rows a second', 17 <= len(rows) <= 22 and not any(r['sub'] for r in rows), len(rows))
viewer.close()

viewer = Viewer()
rows = viewer.everything(2)
check('no audio for a viewer that does not ask', len(rows) > 90 and all('version' in r for r in rows), len(rows))
viewer.close()

viewer = Viewer('?audio=1')
rows = viewer.everything(2)
heard = [r for r in rows if r.get('kind') == 2]
check('the audio spectrum on request, without the oscilloscope', len(heard) > 45 and not any(r.get('kind') == 3 for r in rows), len(heard))
check('each receiver has its own tone', all(r['data'].index(230) * r['step'] == (1500 if r['sub'] else 1000)
                                            and r['count'] == len(r['data']) == 200 and r['attenuator'] == 1 for r in heard))
viewer.close()

viewer = Viewer('?receiver=sub&oscilloscope=1')
rows = viewer.everything(2)
traces = [r for r in rows if r.get('kind') == 3]
check('the oscilloscope on request, for one receiver', len(traces) > 45 and all(r['sub'] for r in rows) and not any(r.get('kind') == 2 for r in rows), len(traces))
check('its settings and columns', all((r['count'], len(r['data']), r['attenuator'], r['setting']) == (200, 400, 2, 4)
                                      and min(r['data'][::2]) >= 150 and max(r['data'][1::2]) <= 100 for r in traces))
viewer.close()

slow, quick = Viewer(), Viewer('?receiver=main')
quick.rows(.5)
count = len(quick.rows(4))     # the slow one reads nothing meanwhile
check("a viewer that doesn't read can't hold up another", count >= 95, count)
slow.close()
quick.close()

limited = Viewer('?ack=1')
time.sleep(3)
limited.socket.settimeout(1.5)
count = len(limited.rows(1))
check('a viewer that acknowledges nothing gets one window of rows', count == 16, count)
limited.acknowledge(16)
rows = limited.rows(1)
check('and new ones once it does', 0 < len(rows) <= 16 and rows[0]['sequence'] > 40, len(rows))
limited.close()

check('refuses another web site', Viewer(origin='http://example.com').code == 403)
page = urllib.request.urlopen('http://127.0.0.1:%d/spectrum' % WEB).read()
check('the page is there', b'spectrum-data' in page)

if SERIAL:
    time.sleep(6)       # past the start, when lost packets aren't counted
    before = state()
    viewer = Viewer('?receiver=main')
    tell(pico, 'damage')
    rows = viewer.rows(3)
    viewer.close()
    after = state()
    check('leaves out damaged packets and counts them as lost', after['packetsMissed'] - before['packetsMissed'] == 10, (before, after))
    check('says how many were damaged', after['packetsDamaged'] - before['packetsDamaged'] >= 10, after['packetsDamaged'])
    check('shows nothing damaged, and carries on', len(rows) > 55 and all(max(r['levels']) == 220 and r['span'] == 20000 for r in rows), len(rows))
else:
    check('no count of damaged packets over USB', state()['packetsDamaged'] is None)

tell(pico, 'noframes')
check('says when the radio is on but sends no spectrum', wait_for("the radio is on but isn't sending", 10), state()['message'])
tell(pico, 'off')
check('says when the radio is off', wait_for('nothing heard from the radio', 15), state()['message'])
tell(pico, 'frames')
check('carries on when the radio is back', wait_for('receiving', 5))

viewer = Viewer()
pico.kill()
check('notices the Pico being unplugged', wait_for("isn't connected", 20), state()['message'])
pico = plug_in()
check('finds it again', wait_for('receiving', 10))
viewer.rows(1)
check('the same viewer carries on', len(viewer.rows(2)) >= 90)
viewer.close()

server.terminate()
check('the server stops promptly', server.wait(10) == 0)
print(sum(results), 'of', len(results), 'passed')
raise SystemExit(0 if all(results) else 1)
