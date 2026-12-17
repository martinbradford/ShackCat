// SCU-LAN101 Pico firmware: frame capture from the ACC socket (PIO and DMA).
// SPDX-License-Identifier: GPL-3.0-or-later
#pragma once
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

// The radio's frame is 4096 bytes. Twice that, so a longer frame shows up as
// longer rather than being cut.
#define CAPTURE_BUF_BYTES 8192

typedef struct
{
    const uint8_t *data;
    uint32_t length;
    uint32_t lost_before;   // frames dropped just before this one, for want of a buffer
} capture_frame_t;

void capture_start(bool sample_falling);

// The oldest frame waiting, if any. Give it back with capture_release().
bool capture_get(capture_frame_t *frame);
void capture_release(void);
