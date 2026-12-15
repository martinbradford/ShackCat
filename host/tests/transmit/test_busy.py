"""Programs waiting for a slow radio don't hold up the audio."""
from harness import *

start_radio()
start_server(60)
audio = Audio()
time.sleep(1)
running = True
answers = [0]


def raw_program():
    with socket.create_connection(('127.0.0.1', RAW)) as s:
        s.settimeout(5)
        while running:
            s.sendall(b'FB;FA014074000;ID;')
            heard = b''
            while not heard.endswith(b'ID0681;') and running:
                try:
                    heard += s.recv(4096)
                except TimeoutError:
                    break
            answers[0] += 1
            time.sleep(.05)


def window():
    """The Windows client asks for the status four times a second, and so may a web page."""
    while running:
        try:
            status()
        except OSError:
            pass
        time.sleep(.2)


def wsjtx():
    rig = Rig()
    while running:
        try:
            rig.ask('f')
        except OSError:
            rig = Rig()
        time.sleep(.2)


people = [threading.Thread(target=t, daemon=True) for t in [raw_program] * 3 + [window] * 6 + [wsjtx] * 2]
for p in people:
    p.start()
time.sleep(2)
before = status()['transmitAudio']['gaps']
slowest = 0
for _ in range(8):
    control('sleep 800')
    # The time for the Pi to notice a new visitor shows whether it still does other work.
    for _ in range(6):
        t = time.time()
        with socket.create_connection(('127.0.0.1', WEB)) as s:
            s.sendall(b'GET /dashboard-is-not-here HTTP/1.1\r\nHost: x\r\nConnection: close\r\n\r\n')
            s.recv(100)
        slowest = max(slowest, time.time() - t)
        time.sleep(.1)
    time.sleep(1)
gaps = status()['transmitAudio']['gaps'] - before
check('no gaps in the audio while the radio is slow', gaps == 0, gaps)
check('the Pi answers others meanwhile', slowest < .1, '%.0f ms at worst' % (slowest * 1000))
running = False
for p in people:
    p.join(6)
audio.close()
check('the programs got their answers', answers[0] > 30, answers[0])
finish()
