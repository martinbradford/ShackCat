#!/usr/bin/env python3
"""Check the packets from the Pico's ACC capture firmware.

Reads the port for a while, then reports frames, gaps and bytes outside any
packet. With the scu_lan101_selftest firmware, add --self-test to compare every
byte of every frame with what the simulated radio sent.

    python3 tools/check_pico_capture.py --self-test --seconds 60

The port is $SCULAN101_PICO_PORT, or /dev/ttyACM0.
"""
import argparse
import os
import select
import struct
import sys
import time
import tty

FRAME_BYTES = 4096


def expected_frame(number):
    """The same frame as next_frame() in firmware/pico2w/src/self_test.c."""
    mask = 0xFFFFFFFF
    x = ((number + 1) * 2654435761) & mask or 1
    words = [number]
    for _ in range(FRAME_BYTES // 4 - 1):
        x ^= (x << 13) & mask
        x ^= x >> 17
        x ^= (x << 5) & mask
        words.append(x)
    return struct.pack("<%dI" % len(words), *words)


def main():
    parser = argparse.ArgumentParser(description="Check the Pico's ACC capture packets.")
    parser.add_argument("--port", default=os.environ.get("SCULAN101_PICO_PORT", "/dev/ttyACM0"))
    parser.add_argument("--seconds", type=float, default=30)
    parser.add_argument("--self-test", action="store_true", help="compare every byte")
    args = parser.parse_args()

    port = os.open(args.port, os.O_RDWR | os.O_NOCTTY)
    tty.setraw(port)
    # While nobody reads, the Pico fills its USB buffer with whole packets and
    # drops the rest. Read past those old ones, so that gap isn't counted.
    end = time.monotonic() + 1
    while time.monotonic() < end:
        if select.select([port], [], [], 0.1)[0]:
            os.read(port, 65536)

    data = bytearray()
    frames = gaps = stray = bad_frames = bad_bytes = wrong_length = skipped = 0
    last_seq = last_number = first = last = None
    end = time.monotonic() + args.seconds
    while time.monotonic() < end:
        if not select.select([port], [], [], 0.5)[0]:
            continue
        data += os.read(port, 65536)
        while len(data) >= 8:
            if data[:2] != b"YA" or data[2:3] not in (b"F", b"T"):
                del data[0]
                stray += last_seq is not None   # the first packet may be joined part-way
                continue
            kind, flags, length, seq = struct.unpack_from("<xxcBHH", data)
            if len(data) < 8 + length:
                break
            payload = bytes(data[8:8 + length])
            del data[:8 + length]
            if last_seq is not None:
                gaps += (seq - last_seq - 1) & 0xFFFF
            last_seq = seq
            if kind == b"T":
                print(payload.decode("ascii", "replace"), flush=True)
                continue
            frames += 1
            last = time.monotonic()
            first = first or last
            wrong_length += length != FRAME_BYTES
            if args.self_test and length == FRAME_BYTES:
                number = struct.unpack_from("<I", payload)[0]
                if last_number is not None and number != last_number + 1:
                    skipped += 1
                last_number = number
                want = expected_frame(number)
                if payload != want:
                    bad_frames += 1
                    bad_bytes += sum(a != b for a, b in zip(payload, want))
    os.close(port)

    rate = (frames - 1) / (last - first) if frames > 1 else 0
    print(f"{frames} frames, {rate:.2f} a second; missing packets {gaps}, stray bytes {stray}, "
          f"frames not {FRAME_BYTES} bytes {wrong_length}")
    bad = gaps or stray or wrong_length or not frames
    if args.self_test:
        print(f"frames with wrong bytes {bad_frames} ({bad_bytes} bytes), "
              f"breaks in the frame count {skipped}")
        bad = bad or bad_frames or skipped
    print("FAIL" if bad else "PASS")
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
