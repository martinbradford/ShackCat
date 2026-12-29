// ShackCat Pico firmware: the check on packets sent over the serial link.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// No Pico code here, so it can be tested on any computer.
#pragma once
#include <stddef.h>
#include <stdint.h>

// In the header's flags: a CRC follows the payload. Never set over USB.
#define PACKET_HAS_CRC 0x80
#define PACKET_CRC_BYTES 4

// The usual CRC-32 (zlib's). Start with 0; carry on with the last result.
void packet_crc_start(void);
uint32_t packet_crc(uint32_t crc, const uint8_t *data, size_t length);
