// ShackCat Pico firmware: the check on packets sent over the serial link.
// SPDX-License-Identifier: GPL-3.0-or-later
#include "packet_crc.h"

static uint32_t table[256];

void packet_crc_start(void)
{
    for (uint32_t i = 0; i < 256; i++)
    {
        uint32_t c = i;
        for (int bit = 0; bit < 8; bit++) c = c & 1 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        table[i] = c;
    }
}

uint32_t packet_crc(uint32_t crc, const uint8_t *data, size_t length)
{
    crc = ~crc;
    while (length--) crc = table[(crc ^ *data++) & 0xff] ^ (crc >> 8);
    return ~crc;
}
