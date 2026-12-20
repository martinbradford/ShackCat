// SCU-LAN101 Pico firmware: the heartbeat link, ACC pin 12 back to pin 11.
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <stdbool.h>
#include <stdint.h>

void heartbeat_start(void);             // starts with the link off
void heartbeat_link(bool on);
bool heartbeat_linked(void);
uint32_t heartbeat_count(void);         // bursts heard from the radio
