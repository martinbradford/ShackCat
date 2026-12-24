"""The client's CAT bridge keeps the program's COM port through a break in the link to the Pi,
and passes on a release the program sent during it, but never a late request to transmit.
Run with run.sh, which builds the bridge and sets BRIDGE_FOLDER."""
import os, pty, tty, socket, subprocess, time
S = os.environ['BRIDGE_FOLDER']
master, slave = pty.openpty(); tty.setraw(master); tty.setraw(slave)
name = os.ttyname(slave); os.close(slave)
srv = socket.socket(); srv.setsockopt(socket.SOL_SOCKET, socket.SO_REUSEADDR, 1); srv.bind(('127.0.0.1', 0))
port = srv.getsockname()[1]
results = []
def check(n, ok, d=''):
    results.append(ok); print(('PASS ' if ok else 'FAIL ') + n, d, flush=True)
def prog(text): os.write(master, text.encode())
def recv_for(conn, seconds):
    conn.settimeout(.1); got = b''; end = time.time() + seconds
    while time.time() < end:
        try:
            d = conn.recv(4096)
            if not d: break
            got += d
        except socket.timeout: pass
    return got.decode()
# Commands before the Pi is there go on at the first join; TX1 doesn't.
dotnet = os.environ['BRIDGE_DOTNET']
env = dict(os.environ, LD_PRELOAD=S + '/shim.so', DOTNET_ROOT=os.path.dirname(os.path.realpath(dotnet)))
bridge = subprocess.Popen([dotnet, S + '/bridge/BridgeTest.dll', name, str(port), '40'],
                          env=env, stdout=open(S + '/bridge.log', 'w'), stderr=subprocess.STDOUT)
time.sleep(1.5)
prog('ID;FA;TX1;')
srv.listen()
srv.settimeout(10)
c1, _ = srv.accept()
first = recv_for(c1, 1.5)
check('first join passes on what came before, but not a late TX1', first == 'ID;FA;', repr(first))
prog('TX1;')
check('keys while joined', recv_for(c1, 1) == 'TX1;')
c1.close()  # the Pi drops the connection
time.sleep(.3)
prog('FA;TX0;FB;')
c2, _ = srv.accept()
got = recv_for(c2, 1.5)
check('after a break: only the missed release', got == 'TX0;', repr(got))
prog('FA;')
check('carries on normally', recv_for(c2, 1) == 'FA;')
c2.close(); time.sleep(.3)
prog('TX0;TX1;')
c3, _ = srv.accept()
got = recv_for(c3, 1.5)
check('a request to transmit after the release is not sent late', got == '', repr(got))
c3.close(); time.sleep(.3)
prog('TX1;FA;')
c4, _ = srv.accept()
got = recv_for(c4, 1.5)
check('a missed TX1 alone sends nothing', got == '', repr(got))
bridge.kill()
print(sum(results), 'of', len(results), 'passed')
raise SystemExit(0 if all(results) else 1)
