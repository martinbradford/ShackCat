"""Starts a separate server against the simulated radio, and plays the parts of the audio
client and of the CAT program. Run the tests with run.sh, which sets TEST_FOLDER and TEST_SERVER.
"""
import atexit, base64, json, math, os, signal, socket, struct, subprocess, threading, time
import urllib.error, urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))
TOOLS = os.path.join(HERE, '..', '..', '..', 'tools')
FOLDER = os.environ['TEST_FOLDER']
SERVER = os.environ['TEST_SERVER']
DOTNET = os.environ['TEST_DOTNET']
UDP = 'udp' in os.environ.get('TEST_LINK', '')
POLLING = os.environ.get('TEST_POLLING') == '1'  # the server asks the radio all the time
NARROW = 'narrow' in os.environ.get('TEST_LINK', '')
WEB, RIG, RAW = 18080, 14532, 14534
BASE = 'http://127.0.0.1:%d' % WEB

tone = b''.join(struct.pack('<hh', v, v) for v in (int(8000 * math.sin(2 * math.pi * i / 48)) for i in range(240)))
mono = b''.join(tone[4 * i:4 * i + 2] for i in range(240))
narrow = b''.join(tone[16 * i:16 * i + 2] for i in range(60))
radio = None
server = None
results = []


@atexit.register
def leave_nothing_running():
    for process in (server, radio):
        if process and process.poll() is None:
            process.kill()


def start_radio():
    global radio
    for name in ('port', 'ctl'):
        try:
            os.remove(FOLDER + '/' + name)
        except OSError:
            pass
    radio = subprocess.Popen(['python3', HERE + '/fakeradio.py', FOLDER])
    while not os.path.exists(FOLDER + '/port'):
        time.sleep(.05)
    time.sleep(.3)


def start_server(max_seconds=6, **extra):
    global server
    env = {k: v for k, v in os.environ.items() if not k.startswith('SHACKCAT_')}
    env.update(DOTNET_ROOT=os.path.dirname(os.path.realpath(DOTNET)), LD_PRELOAD=FOLDER + '/shim.so',
               ALSA_CONFIG_PATH=FOLDER + '/asound.conf',
               SHACKCAT_CAT_PORT=open(FOLDER + '/port').read(), SHACKCAT_TX_AUDIO_DEVICE='txfile',
               SHACKCAT_WEB_PORT=str(WEB), SHACKCAT_RIGCTL_PORT=str(RIG), SHACKCAT_RAW_CAT_PORT=str(RAW), SHACKCAT_TX_ENABLE='1',
               SHACKCAT_TX_MAX_SECONDS=str(max_seconds), SHACKCAT_DATA_FOLDER=FOLDER + '/data')
    if POLLING:
        env.update(SHACKCAT_CAT_POLLING='1')
    env.update(extra)
    server = subprocess.Popen([DOTNET, SERVER + '/ShackCat.Server.dll'], env=env,
                              stdout=open(FOLDER + '/server.log', 'a'), stderr=subprocess.STDOUT)
    for _ in range(80):
        time.sleep(.25)
        try:
            if status()['radio']['radioOn']:
                return
        except OSError:
            pass
    raise Exception('the test server did not start: see ' + FOLDER + '/server.log')


def stop_server():
    server.terminate()
    server.wait(20)


def finish():
    if server.poll() is None:
        stop_server()
    radio.kill()
    print(sum(results), 'of', len(results), 'passed')
    raise SystemExit(0 if all(results) else 1)


def status():
    return json.load(urllib.request.urlopen(BASE + '/status', timeout=3))


def post(path, headers=None, body=b''):
    """Returns the HTTP status, the reply and how long it took."""
    started = time.time()
    try:
        reply = urllib.request.urlopen(
            urllib.request.Request(BASE + path, method='POST', data=body, headers=headers or {}), timeout=10)
        code, text = reply.status, reply.read()
    except urllib.error.HTTPError as e:
        code, text = e.code, e.read()
    return code, text.decode(), round(time.time() - started, 1)


def control(order):
    """Gives the simulated radio an order, and waits until it has it."""
    with open(FOLDER + '/ctl.new', 'w') as f:
        f.write(order)
    os.rename(FOLDER + '/ctl.new', FOLDER + '/ctl')
    for _ in range(50):
        time.sleep(.02)
        if not os.path.exists(FOLDER + '/ctl'):
            break


def own_address():
    """This computer's address on the network. Nothing is sent: UDP only looks up the route."""
    with socket.socket(socket.AF_INET, socket.SOCK_DGRAM) as s:
        s.connect(('192.0.2.1', 9))
        return s.getsockname()[0]


class Rig:
    """A CAT program, as WSJT-X with Hamlib."""
    def __init__(self):
        self.socket = socket.create_connection(('127.0.0.1', RIG))
        self.socket.settimeout(5)

    def ask(self, command):
        self.socket.sendall((command + '\n').encode())
        return self.socket.recv(4096).decode().strip()

    def key(self):
        return self.ask('T 1') == 'RPRT 0'

    def refused(self):
        return self.ask('T 1') == 'RPRT -9'

    def unkey(self):
        return self.ask('T 0')

    def close(self):
        self.socket.close()


class Audio:
    """The Windows client's transmit audio: a steady tone, over TCP or UDP, full or narrow."""
    def __init__(self, host='127.0.0.1', udp=UDP, small=NARROW, modern=None):
        self.small = small
        self.silent = False  # only say how many blocks are silent
        modern = small if modern is None else modern
        self.socket = socket.create_connection((host, WEB))
        self.running = True
        self.sending = True
        self.udp = None
        key = base64.b64encode(os.urandom(16)).decode()
        path = '/transmit-audio?bufferMs=60' + ('&link=udp' if udp else '') + ('&format=narrow&channels=mixed' if small else '')
        lines = ['GET ' + path + ' HTTP/1.1', 'Host: x', 'Connection: Upgrade', 'Upgrade: websocket',
                 'Sec-WebSocket-Version: 13', 'Sec-WebSocket-Key: ' + key]
        if modern:
            lines.append('Sec-WebSocket-Protocol: ' + (modern if isinstance(modern, str) else 'shackcat-formats'))
        self.socket.sendall(('\r\n'.join(lines) + '\r\n\r\n').encode())
        reply = self.socket.recv(4096)
        self.code = reply.split()[1].decode()
        if self.code != '101':
            return
        self.accepted = b'shackcat-' in reply
        if udp:
            frame = reply.split(b'\r\n\r\n', 1)[1]
            while len(frame) < 2 or len(frame) < 2 + frame[1]:
                frame += self.socket.recv(4096)
            offer = frame[2:].decode().split()
            self.token = int(offer[2], 16)
            self.udp = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
            self.udp.connect((host, int(offer[1])))
        threading.Thread(target=self.send_tone, daemon=True).start()

    def send_tone(self):
        number = 0
        due = time.time()
        silent = False
        while self.running:
            if number % 2 == 0:
                silent = self.silent  # silent blocks go in pairs, so only change between pairs
            if self.sending:
                try:
                    self.send_block(number, silent)
                except OSError:
                    return
            number += 1
            due += .005
            if due > time.time():
                time.sleep(max(0, due - time.time()))

    def send_block(self, number, silent):
        if silent:
            if number % 2 == 1:
                if self.udp:
                    self.udp.send(struct.pack('<BBBBQII', 1, 3, 0x11 if self.small else 1, 2, self.token, number - 1,
                                              int(time.time() * 1e6) & 0xffffffff))
                else:
                    self.socket.sendall(b'\x82\x85\0\0\0\0' + struct.pack('<IB', number - 1, 2))
            return
        if self.udp:
            repeat = number >= 4
            sound = narrow if self.small else mono
            self.udp.send(struct.pack('<BBBBQII', 1, 2, 0x11 if self.small else 1, 4 if repeat else 0, self.token, number,
                                      int(time.time() * 1e6) & 0xffffffff) + sound + (sound if repeat else b''))
        else:
            block = struct.pack('<I', number) + (narrow if self.small else tone)
            length = bytes([0x80 | 126]) + struct.pack('>H', len(block)) if len(block) > 125 else bytes([0x80 | len(block)])
            self.socket.sendall(b'\x82' + length + b'\0\0\0\0' + block)

    def close(self):
        self.running = False
        self.socket.close()


def radio_log():
    return [line.split(' ', 1) for line in open(FOLDER + '/radio.log').read().splitlines()]


def edges(since):
    """What happened at the radio since a moment, each with the seconds after it."""
    return [(round(float(at) - since, 2), what) for at, what in radio_log() if float(at) >= since]


def stopped_within(since, seconds):
    """The radio's first change after a moment is to receive, and soon enough."""
    happened = [(at, what) for at, what in edges(since) if what.startswith('TX')]
    return bool(happened) and happened[0][1].startswith('TX 0') and 0 <= happened[0][0] < seconds


def check(name, passed, detail=''):
    results.append(bool(passed))
    print(('PASS ' if passed else 'FAIL ') + name + ('  ' + str(detail) if detail != '' else ''), flush=True)


def last_event():
    return status()['transmit']['lastEvent'][9:].split(';')[0]


def transmitting():
    return status()['radio']['transmitting']
