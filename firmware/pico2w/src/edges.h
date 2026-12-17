// SCU-LAN101 Pico firmware: rising edges per second on each ACC input.
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <stdint.h>

enum { EDGE_CS, EDGE_CLOCK, EDGE_DATA2, EDGE_DATA1, EDGE_INPUTS };
extern const char *const edge_names[EDGE_INPUTS];

void edges_start(void);
void edges_tick(void);                  // call once a second
uint32_t edges_per_second(int input);   // as of the last tick
