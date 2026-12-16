#!/usr/bin/env python3
"""Checks and repairs a card made by copy-card.sh, when the Pi's own card can't be trusted.

A failing card can give back wrong data now and then without reporting an error. This reads every
file again from both cards, past the memory cache. Where they differ, it reads the Pi's card many
times and takes the version that matches Debian's own checksum, or else the most common one.
Only the new card is written. Run it with:  sudo tools/check-card.py
"""
import collections, concurrent.futures, glob, hashlib, mmap, os, re, stat, subprocess, sys, tempfile, time

READS = 25
CHUNK = 1 << 20
SKIP = {'/var/swap', '/etc/fstab'}  # made afresh by the Pi, and checked separately


def stop(text):
    sys.exit('\nStopped: ' + text)


def run(*command):
    return subprocess.run(command, check=True, capture_output=True, text=True).stdout.strip()


def read(path, buffer):
    """The file as the card gives it now, not as remembered."""
    f = os.open(path, os.O_RDONLY | os.O_DIRECT | os.O_NOFOLLOW)
    try:
        size, parts, at = os.fstat(f).st_size, [], 0
        while at < size:
            n = os.preadv(f, [buffer], at)
            if n <= 0:
                break
            parts.append(buffer[:n])
            at += n
        return b''.join(parts)
    finally:
        os.close(f)


def digest(data):
    return hashlib.md5(data).hexdigest()


def references():
    """Debian's checksum of each file that belongs to a package."""
    known = {}
    for name in glob.glob('/var/lib/dpkg/info/*.md5sums'):
        with open(name, errors='replace') as f:
            for line in f:
                parts = line.rstrip('\n').split('  ', 1)
                if len(parts) == 2 and re.fullmatch('[0-9a-f]{32}', parts[0]):
                    path = '/' + parts[1]
                    known[os.path.join(os.path.realpath(os.path.dirname(path)), os.path.basename(path))] = parts[0]
    return known


def best_version(path, wanted, buffer):
    """The right contents, how sure that is, and the share of reads that agreed on the worst place."""
    if wanted:
        for _ in range(3):
            try:
                data = read(path, buffer)
            except OSError:
                break
            if digest(data) == wanted:
                return data, 'matches Debian', 1
    # A file with several weak places may never be read right in one go, so settle each 4 KB apart.
    size, parts, share = os.stat(path).st_size, [], 1
    f = os.open(path, os.O_RDONLY | os.O_DIRECT | os.O_NOFOLLOW)
    try:
        for at in range(0, size, CHUNK):
            seen = [collections.Counter() for _ in range(0, min(CHUNK, size - at), 4096)]
            for _ in range(READS):
                try:
                    n = os.preadv(f, [buffer], at)
                except OSError:
                    continue
                for k in range(0, n, 4096):
                    seen[k // 4096][buffer[k:min(k + 4096, n)]] += 1
            for counts in seen:
                if not counts:
                    return None, 'unreadable', 0
                block, count = counts.most_common(1)[0]
                parts.append(block)
                share = min(share, count / READS)
    finally:
        os.close(f)
    data = b''.join(parts)
    return data, 'matches Debian' if digest(data) == wanted else f'at least {share:.0%} of reads agree', share


def write(path, data):
    """New contents in the same file, so its owner, permissions and links stay as they are."""
    before = os.stat(path)
    with open(path, 'r+b') as f:
        f.write(data)
        f.truncate()
        f.flush()
        os.fsync(f.fileno())
    os.utime(path, ns=(before.st_atime_ns, before.st_mtime_ns))


def compare(old_root, new_root, known, skip=()):
    """Returns the files that were repaired, that can't be trusted, and that are in use."""
    repaired, doubtful, busy = [], [], []
    paths = []
    device = os.stat(old_root).st_dev
    for folder, names, files in os.walk(old_root):
        names[:] = [n for n in names if os.lstat(os.path.join(folder, n)).st_dev == device]
        paths += [os.path.join(folder, n) for n in files]
    total = len(paths)
    old_buffer, new_buffer = mmap.mmap(-1, CHUNK), mmap.mmap(-1, CHUNK)
    with concurrent.futures.ThreadPoolExecutor(2) as both:
        for i, old in enumerate(paths):
            if i % 500 == 0 or i == total - 1:
                print(f'\r  {i + 1} of {total} files, {len(repaired)} repaired ', end='', flush=True)
            name = '/' + os.path.relpath(old, old_root)
            new = os.path.join(new_root, name[1:])
            try:
                before = os.lstat(old)
                if not stat.S_ISREG(before.st_mode) or name in skip:
                    continue
                there = os.lstat(new) if os.path.lexists(new) else None
            except OSError:
                busy.append(name)
                continue
            if there is None:
                busy.append(name + ' (made since the copy)')
                continue

            a, b = both.submit(read, old, old_buffer), both.submit(read, new, new_buffer)
            try:
                a, b = digest(a.result()), b.result()
            except OSError:
                a, b = None, b.result() if b.exception() is None else b''
            got, wanted = digest(b), known.get(name)
            if got == wanted or (a == got and wanted is None):
                continue

            data, why, share = best_version(old, wanted, old_buffer)
            try:
                now = os.lstat(old)
            except OSError:
                now = None
            if now is None or (now.st_size, now.st_mtime_ns) != (there.st_size, there.st_mtime_ns):
                # Written to since the copy, so it is meant to differ. Take it as it is now.
                if data is not None and now is not None:
                    write(new, data)
                busy.append(name)
                continue
            if data is None:
                doubtful.append(f'{name}: {why}')
                continue
            if digest(data) != got:
                write(new, data)
                if read(new, new_buffer) != data:
                    doubtful.append(f'{name}: the NEW card gave back something else')
                    continue
                repaired.append(f'{name}: {why}')
            # A settled answer that isn't Debian's is normally a settings file that was changed.
            if why != 'matches Debian' and share < 0.4:
                doubtful.append(f'{name}: {why}')
            elif wanted and digest(data) != wanted and not name.startswith('/etc/'):
                doubtful.append(f'{name}: steady, but not as Debian supplied it')
    print()
    return repaired, doubtful, busy


def test_size(folder):
    """Writes marks all over the free space: a card that is smaller than it claims loses them."""
    path = os.path.join(folder, 'size-test')
    space = os.statvfs(folder)
    size = int(space.f_bavail * space.f_frsize * 0.98) // (1 << 26) << 26
    f = os.open(path, os.O_RDWR | os.O_CREAT | os.O_DIRECT, 0o600)
    try:
        os.posix_fallocate(f, 0, size)
        block = mmap.mmap(-1, 4096)
        spots = range(0, size, 1 << 26)
        for at in spots:
            block[:] = hashlib.sha512(b'%d' % at).digest() * 64
            os.pwrite(f, block, at)
        os.fsync(f)
        good = 0
        for at in spots:
            os.preadv(f, [block], at)
            good += block[:] == hashlib.sha512(b'%d' % at).digest() * 64
        return good, len(spots)
    finally:
        os.close(f)
        os.unlink(path)


def main():
    if os.geteuid() != 0:
        stop(f'run it with sudo:  sudo {sys.argv[0]}')
    source = run('findmnt', '-no', 'SOURCE', '/')
    own_disk = '/dev/' + run('lsblk', '-no', 'PKNAME', source)
    own_id = run('blkid', '-s', 'PARTUUID', '-o', 'value', source).rsplit('-', 1)[0]
    disks = [l.split() for l in run('lsblk', '-dnpbo', 'NAME,TRAN,TYPE,SIZE').splitlines()]
    cards = [d[0] for d in disks if len(d) == 4 and d[1] == 'usb' and d[2] == 'disk' and int(d[3]) > 0]
    if len(cards) != 1 or cards[0] == own_disk:
        stop(f'expected one card in a USB reader, but found {len(cards)}.')
    parts = [l.split() for l in run('lsblk', '-nrpo', 'NAME,FSTYPE,LABEL,MOUNTPOINT', cards[0]).splitlines()[1:]]
    if [p[1:] for p in parts] != [['vfat', 'bootfs'], ['ext4', 'rootfs']]:
        stop(f"{cards[0]} isn't a card made by copy-card.sh, or it is in use: {parts}")
    boot, root = parts[0][0], parts[1][0]
    new_id = run('blkid', '-s', 'PARTUUID', '-o', 'value', root).rsplit('-', 1)[0]
    if new_id == own_id:
        stop('both cards have the same number.')
    print(f'Checking {cards[0]} against {own_disk}. Only {cards[0]} is written.', flush=True)

    work = tempfile.mkdtemp()
    old, new = work + '/old', work + '/new'
    os.mkdir(old)
    os.mkdir(new)
    mounted = []
    try:
        for command in (['mount', '--bind', '/', old], ['mount', '-o', 'noatime', root, new], ['mount', boot, new + '/boot/firmware']):
            run(*command)
            mounted.append(command[-1])

        print('Is the new card as big as it says?', flush=True)
        good, marks = test_size(new)
        if good != marks:
            stop(f'NO: only {good} of {marks} marks came back. Use a different card.')
        print(f'  Yes, {marks} marks written all over it came back.')

        print("Copying what has changed since...", flush=True)
        run('rsync', '-aHAXx', '--numeric-ids', '--delete', '--exclude=/var/swap', '--exclude=/etc/fstab',
            '--exclude=/boot/firmware/', '--exclude=/lost+found', old + '/', new + '/')
        os.sync()

        print('Reading every file from both cards. This takes about 10 to 20 minutes...', flush=True)
        repaired, doubtful, busy = compare(old, new, references(), SKIP)
        print('Reading the start-up files...', flush=True)
        more = compare('/boot/firmware', new + '/boot/firmware', {}, {'/cmdline.txt'})
        for found, extra in zip((repaired, doubtful, busy), more):
            found += ['/boot/firmware' + e for e in extra]

        for name in ('/etc/fstab', '/boot/firmware/cmdline.txt'):
            data, _, _ = best_version(name, None, mmap.mmap(-1, CHUNK))
            data = data.replace(own_id.encode(), new_id.encode())
            if f'PARTUUID={new_id}-02'.encode() not in data:
                stop(f"{name} doesn't name the new card.")
            with open(new + name, 'rb') as f:
                if f.read() != data:
                    write(new + name, data)
                    repaired.append(name)
        os.sync()
    finally:
        for place in reversed(mounted):
            subprocess.run(['umount', place], check=False)
        for folder in (old, new, work):
            os.rmdir(folder)
    for check in (['e2fsck', '-fn', root], ['fsck.vfat', '-n', boot]):
        if subprocess.run(check, capture_output=True).returncode != 0:
            doubtful.append(f'the file system on {check[-1]} has errors')

    print()
    for title, found in (('Repaired on the new card', repaired), ('In use or changed since, so updated or left', busy),
                         ('STILL IN DOUBT', doubtful)):
        print(f'{title}: {len(found)}')
        for line in found[:60]:
            print('   ' + line)
    print('\nFinished: ' + ('some files are still in doubt, see above.' if doubtful else 'every file on the new card has been checked.'))


class Log:
    """Also kept in memory, so that the result can be read afterwards."""
    def __init__(self, stream, path):
        self.stream, self.file = stream, open(path, 'w')

    def write(self, text):
        self.stream.write(text)
        self.file.write(text)

    def flush(self):
        self.stream.flush()
        self.file.flush()


if __name__ == '__main__':
    if os.geteuid() == 0:
        sys.stdout = Log(sys.stdout, '/run/check-card.log')
    os.environ['PATH'] = '/usr/sbin:/usr/bin:/sbin:/bin'
    os.environ['LC_ALL'] = 'C'
    main()
