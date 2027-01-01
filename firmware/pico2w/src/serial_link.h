// ShackCat Pico firmware: the serial link to the Pi's GPIO header.
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <stdbool.h>
#include <stdint.h>

void serial_link_start(void);

// Call often: takes in what the Pi sent, and keeps the data flowing.
void serial_link_poll(uint32_t now_ms);

// Whether the Pi's server is there. It says so once a second.
bool serial_link_up(void);

// The next byte from the Pi, or -1.
int serial_link_read(void);

// Queues a packet with its CRC, whole or not at all. Never waits.
bool serial_link_send(const uint8_t header[8], const uint8_t *data, uint16_t length);
