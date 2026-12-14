"""A crash while transmitting: the next start releases the radio, and so does the script
that systemd runs after the server ends."""
from harness import *
import harness

start_radio()
start_server()
for way in ('restart', 'script'):
    rig = Rig()
    audio = Audio()
    time.sleep(.6)
    check('keys', rig.key())
    t = time.time()
    harness.server.kill()
    harness.server.wait()
    time.sleep(1)
    check('crash leaves it keyed', not edges(t))
    if way == 'restart':
        start_server()
        check('restart releases it', not transmitting(), edges(t))
    else:
        run = subprocess.run(['bash', TOOLS + '/release-transmit.sh'], capture_output=True, text=True, timeout=10,
                             env=dict(os.environ, SCULAN101_CAT_PORT=open(FOLDER + '/port').read()))
        time.sleep(.2)
        check('script releases it', bool(edges(t)), (edges(t), run.returncode, run.stdout, run.stderr))
finish()
