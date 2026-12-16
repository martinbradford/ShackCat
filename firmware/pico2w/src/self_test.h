// SCU-LAN101 Pico firmware: simulated radio, for testing without one.
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once

// DRIVES the CS, CLOCK, DATA2 and CNT TX pins. Only in the scu_lan101_selftest build,
// which must never run on a Pico wired to the radio.
void self_test_start(void);

// Send one heartbeat as the radio does, checking each bit comes back on CNT RX.
// Call once a second; takes about 0.5 ms.
void self_test_heartbeat(void);
const char *self_test_text(void);
