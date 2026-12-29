// ShackCat Pico firmware: the serial link to the Pi's GPIO header.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// UART0 at 2 Mbaud with hardware flow control. The radio's 25 frames a second
// need about half of that. A UART neither checks nor repeats, as USB does, so
// each packet carries a CRC and the Pi throws damaged ones away.
//
// The data pin is only driven while the Pi's server is heard. The header's 5 V
// stays on when the Pi is shut down, and its processor must not be fed through
// that pin. RTS may stay on: it is low while the Pico is ready.
#include "serial_link.h"

#include <string.h>

#include "hardware/dma.h"
#include "hardware/gpio.h"
#include "hardware/uart.h"
#include "packet_crc.h"

#define LINK_UART uart0
#define LINK_BAUD 2000000
#define PIN_TX  16  // to the Pi's GPIO5 (RXD3)
#define PIN_RX  17  // from the Pi's GPIO4 (TXD3)
#define PIN_CTS 18  // from the Pi's GPIO7 (RTS3): low while the Pi is ready
#define PIN_RTS 19  // to the Pi's GPIO6 (CTS3): low while the Pico is ready

#define PI_THERE 'k'            // the Pi's server sends this once a second
#define PI_GONE_MS 3000

#define QUEUE_BYTES 16384u      // three frames, as over USB. A power of two
static uint8_t queue[QUEUE_BYTES];
static uint32_t queued, sent;   // running totals; their difference is what waits
static uint32_t sending;        // the part of it that the DMA has
static int dma_channel;

static bool up;
static uint32_t heard_ms;

static uint8_t received[32];
static uint received_count, received_read;

void serial_link_start(void)
{
    packet_crc_start();
    uart_init(LINK_UART, LINK_BAUD);
    uart_set_hw_flow(LINK_UART, true, true);
    const uint pins[] = {PIN_TX, PIN_RX, PIN_CTS, PIN_RTS};
    for (uint i = 0; i < count_of(pins); i++)
    {
        gpio_init(pins[i]);
        gpio_pull_up(pins[i]);      // idle, and "not ready", with nothing connected
    }
    gpio_set_function(PIN_RX, GPIO_FUNC_UART);
    gpio_set_function(PIN_CTS, GPIO_FUNC_UART);
    gpio_set_function(PIN_RTS, GPIO_FUNC_UART);

    dma_channel = dma_claim_unused_channel(true);
    dma_channel_config c = dma_channel_get_default_config(dma_channel);
    channel_config_set_transfer_data_size(&c, DMA_SIZE_8);
    channel_config_set_read_increment(&c, true);
    channel_config_set_write_increment(&c, false);
    channel_config_set_dreq(&c, uart_get_dreq(LINK_UART, true));
    dma_channel_configure(dma_channel, &c, &uart_get_hw(LINK_UART)->dr, queue, 0, false);
}

static void set_up(bool now_up)
{
    if (up == now_up) return;
    up = now_up;
    if (up)
    {
        gpio_set_function(PIN_TX, GPIO_FUNC_UART);
        return;
    }
    dma_channel_abort(dma_channel);
    queued = sent = sending = 0;
    gpio_set_function(PIN_TX, GPIO_FUNC_SIO);   // an input since serial_link_start()
}

static void pump(void)
{
    if (sending)
    {
        if (dma_channel_is_busy(dma_channel)) return;
        sent += sending;
        sending = 0;
    }
    if (queued == sent) return;
    uint32_t at = sent % QUEUE_BYTES;
    sending = MIN(queued - sent, QUEUE_BYTES - at);
    dma_channel_transfer_from_buffer_now(dma_channel, queue + at, sending);
}

void serial_link_poll(uint32_t now_ms)
{
    if (received_read == received_count) received_read = received_count = 0;
    while (received_count < sizeof received && uart_is_readable(LINK_UART))
    {
        uint32_t c = uart_get_hw(LINK_UART)->dr;
        if (c & 0xf00) continue;    // damaged, or a break
        if (c == PI_THERE)
        {
            heard_ms = now_ms;
            set_up(true);
        }
        received[received_count++] = (uint8_t)c;
    }
    if (up && now_ms - heard_ms > PI_GONE_MS) set_up(false);
    pump();
}

bool serial_link_up(void)
{
    return up;
}

int serial_link_read(void)
{
    return received_read < received_count ? received[received_read++] : -1;
}

static void add(const uint8_t *data, uint32_t length)
{
    uint32_t at = queued % QUEUE_BYTES;
    uint32_t first = MIN(length, QUEUE_BYTES - at);
    memcpy(queue + at, data, first);
    memcpy(queue, data + first, length - first);
    queued += length;
}

bool serial_link_send(const uint8_t header[8], const uint8_t *data, uint16_t length)
{
    if (!up || QUEUE_BYTES - (queued - sent) < 8u + length + PACKET_CRC_BYTES) return false;
    uint8_t h[8];
    memcpy(h, header, sizeof h);
    h[3] |= PACKET_HAS_CRC;
    uint32_t crc = packet_crc(packet_crc(0, h, sizeof h), data, length);
    const uint8_t trailer[PACKET_CRC_BYTES] = {(uint8_t)crc, (uint8_t)(crc >> 8),
                                               (uint8_t)(crc >> 16), (uint8_t)(crc >> 24)};
    add(h, sizeof h);
    add(data, length);
    add(trailer, sizeof trailer);
    pump();
    return true;
}
