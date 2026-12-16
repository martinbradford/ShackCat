// SCU-LAN101 Pico firmware: simulated radio, for testing without one.
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once

// DRIVES the CS, CLOCK and DATA2 pins. Only in the scu_lan101_selftest build,
// which must never run on a Pico wired to the radio.
void self_test_start(void);
