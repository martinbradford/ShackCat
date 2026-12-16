// SCU-LAN101 Pico firmware: the ACC socket's pins.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// All are PWM "B" channels, so the PWM hardware can count their edges.
// acc.pio repeats CLOCK and CS: keep the two in step.
#pragma once

#define PIN_CLK   3   // ACC pin 5
#define PIN_CS    5   // ACC pin 6
#define PIN_DATA2 7   // ACC pin 4
#define PIN_DATA1 9   // ACC pin 3, monitored only
