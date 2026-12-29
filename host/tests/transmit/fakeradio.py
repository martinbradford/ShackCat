"""Simulated FTdx101D CAT port on a pseudo-terminal. Never touches the real radio.

Usage: fakeradio.py <folder>
Writes the port's name to <folder>/port and every change of transmit to <folder>/radio.log.
Reads commands from <folder>/ctl: "PC=100" changes a setting as if at the front panel, "ID=0682"
makes it another model of radio, and
"ok", "dead", "stuck", "nopower", "off" and "noff" choose how the radio behaves:
  dead     answers nothing
  stuck    ignores TX0
  nopower  ignores the power setting
  off      switched off, until it gets the power-on sequence
  noff     ignores the power-off command
"lossy" loses every 41st command, or the start of it, as the real one does while it sends
reports. "meter" and "nometer" choose whether it also reports its S-meter all the time, as the real
one does. "untold" and "told" choose whether settings made by CAT are left out of its reports, as the
real one leaves them out. "forget" makes it forget that it should report. "spin 500" turns the dial quickly, and "sleep 800" answers nothing for 800 ms, then catches up.
"""
import os, pty, select, sys, time, tty

folder = sys.argv[1]
master, slave = pty.openpty()
tty.setraw(slave)
tty.setraw(master)
with open(folder + '/port', 'w') as f:
    f.write(os.ttyname(slave))
os.close(slave)

state = {'FA': '014074000', 'FB': '006999300', 'MD0': 'C', 'SM0': '100', 'TX': '0', 'PC': '100', 'FT': '0', 'ST': '0', 'MD1': 'C', 'AG0': '045', 'AN0': '1', 'EX030111': '3', 'EX010111': '1', 'EX010112': '1', 'EX010211': '1', 'EX010213': '1', 'EX010310': '1', 'EX010312': '1', 'EX010413': '1', 'EX010414': '1', 'KM1': 'CQ TEST',
         'PS': '1', 'VS': '0', 'KS': '020', 'SH0': '017', 'NA0': '0', 'AC': '000', 'AI': '0', 'VX': '0', 'MX': '0',
         'ID': '0681', 'RM4': '011000', 'RM5': '022000', 'RM6': '033000'}
LONG_NAMES = ('MD0', 'MD1', 'SM0', 'RM4', 'RM5', 'RM6', 'AG0', 'AN0', 'SH0', 'NA0', 'KM1')
mode = 'ok'
meter = untold = False
metered = 0
previous = 0
handled = 0
spin = iter(())
pending = b''
command_file = open(folder + '/commands.log', 'w', buffering=1)  # every command, for checking what got through
log_file = open(folder + '/radio.log', 'w', buffering=1)


def log(text):
    log_file.write('%.3f %s\n' % (time.time(), text))


def report(name):
    """Auto Information: the radio tells of each change by itself."""
    if state['AI'] == '1' and mode in ('ok', 'lossy'):
        os.write(master, (name + state[name] + ';').encode())


def handle(command):
    global mode, previous, pending, handled
    handled += 1
    if mode == 'lossy' and handled % 41 == 0:
        if handled % 82 == 0:
            os.write(master, b'?;')
        return
    if mode == 'dead':
        return
    if mode == 'off':
        # As the manual: dummy data, then PS1 between 1 and 2 s later. Boots in 4 s.
        now = time.time()
        if command == 'PS1' and 1 < now - previous < 2:
            log('PS1 accepted after %.2f s' % (now - previous))
            time.sleep(4)
            pending = b''
            mode = 'ok'
        previous = now
        return
    if command.startswith('PS') and len(command) == 3:
        if command == 'PS0' and mode != 'noff':
            log('PS0, TX ' + state['TX'])
            mode = 'off'
            state['AI'] = '0'
            previous = 0
        return
    name = next((n for n in LONG_NAMES if command.startswith(n)), command[:8] if command.startswith('EX') else command[:2])
    value = command[len(name):]
    if name not in state and name[:2] in ('ZZ', 'EX'):
        os.write(master, b'?;')
        return
    if command == 'IF':
        os.write(master, ('IF001' + state['FA'] + '+000000' + state['MD0'] + '00000;').encode())
        return
    if value == '':
        os.write(master, (name + state[name] + ';' if name in state else '?;').encode())
        return
    if name == 'PC' and mode == 'nopower':
        log('ignored ' + command)
        return
    if name == 'TX':
        if mode == 'stuck' and value == '0':
            log('ignored TX0')
            return
        if state['TX'] != value:
            log('TX ' + value + ' power ' + state['PC'])
    changed = state.get(name) != value
    state[name] = value
    if changed and name != 'AI' and not untold:
        report(name)


while True:
    try:
        with open(folder + '/ctl') as f:
            order = f.read().strip()
        if '=' in order:
            key, setting = order.split('=')
            state[key] = setting
            if key != 'ID':  # another radio, not a change that this one would report
                report(key)
        else:
            if order.startswith('spin '):  # the dial, turned quickly
                spin = iter(range(int(order[5:])))
            elif order in ('meter', 'nometer'):
                meter = order == 'meter'
            elif order in ('told', 'untold'):
                untold = order == 'untold'
            elif order == 'forget':
                state['AI'] = '0'
            elif order.startswith('sleep '):
                os.remove(folder + '/ctl')
                log('CTL ' + order)
                time.sleep(int(order[6:]) / 1000)
                continue
            else:
                mode = order
        log('CTL ' + order)
        os.remove(folder + '/ctl')
    except OSError:
        pass
    step = next(spin, None)
    if meter and time.time() - metered > .2 and state['AI'] == '1' and mode in ('ok', 'lossy'):
        metered = time.time()
        os.write(master, ('RM0%03d000;' % (100 + int(metered * 5) % 20)).encode())
    if step is not None:
        state['FB'] = '%09d' % (7000000 + step)
        report('FB')
    if not select.select([master], [], [], .01 if step is None else .002)[0]:
        continue
    try:
        pending += os.read(master, 256)
    except OSError:  # nobody has the port open
        time.sleep(.02)
        continue
    while b';' in pending:
        text, pending = pending.split(b';', 1)
        text = text.decode()
        time.sleep(.005 if len(text) <= 3 else 0)  # as slow as the real radio
        command_file.write(text + '\n')
        handle(text)
