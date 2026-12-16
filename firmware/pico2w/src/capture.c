// SCU-LAN101 Pico firmware: frame capture from the ACC socket (PIO and DMA).
// SPDX-License-Identifier: GPL-3.0-or-later
//
// A PIO state machine shifts DATA2 in while CS is low, and DMA writes the bytes
// to a buffer. CS rising raises an interrupt that closes the frame and re-arms
// on the next buffer; the radio leaves about 3.4 ms for that.
#include "capture.h"

#include "acc.pio.h"
#include "acc_pins.h"
#include "hardware/dma.h"
#include "hardware/gpio.h"
#include "hardware/irq.h"
#include "hardware/pio.h"
#include "hardware/sync.h"

#define BUFFERS 3

static uint8_t buffers[BUFFERS][CAPTURE_BUF_BYTES];
static uint32_t lengths[BUFFERS];
static uint32_t lost[BUFFERS];
static volatile bool full[BUFFERS];
static uint filling;        // interrupt side
static uint reading;        // main side
static uint32_t lost_count;

static PIO pio;
static uint sm, offset;
static int dma_channel;

static void arm(void)
{
    dma_channel_set_write_addr(dma_channel, buffers[filling], false);
    dma_channel_set_trans_count(dma_channel, CAPTURE_BUF_BYTES, true);
    pio_sm_set_enabled(pio, sm, true);
}

static void cs_irq(void)
{
    if (!(gpio_get_irq_event_mask(PIN_CS) & GPIO_IRQ_EDGE_RISE)) return;
    gpio_acknowledge_irq(PIN_CS, GPIO_IRQ_EDGE_RISE);

    pio_sm_set_enabled(pio, sm, false);
    // The top bits of the RP2350's count register hold a mode, not a count.
    uint32_t left = dma_channel_hw_addr(dma_channel)->transfer_count & 0x0fffffffu;
    dma_channel_abort(dma_channel);
    pio_sm_clear_fifos(pio, sm);
    pio_sm_restart(pio, sm);    // drops any odd bits, so each frame starts byte-aligned
    pio_sm_exec(pio, sm, pio_encode_jmp(offset));

    uint32_t length = CAPTURE_BUF_BYTES - left;
    if (length)
    {
        uint next = (filling + 1) % BUFFERS;
        if (full[next])
        {
            lost_count++;       // nowhere to put another: reuse this buffer
        }
        else
        {
            lengths[filling] = length;
            lost[filling] = lost_count;
            lost_count = 0;
            __dmb();
            full[filling] = true;
            filling = next;
        }
    }
    arm();
}

void capture_start(bool sample_falling)
{
    const pio_program_t *program =
        sample_falling ? &acc_capture_falling_program : &acc_capture_rising_program;
    hard_assert(pio_claim_free_sm_and_add_program(program, &pio, &sm, &offset));

    pio_sm_config c = sample_falling ? acc_capture_falling_program_get_default_config(offset)
                                     : acc_capture_rising_program_get_default_config(offset);
    sm_config_set_in_pins(&c, PIN_DATA2);
    sm_config_set_in_shift(&c, false, true, 8);     // most significant bit first
    sm_config_set_fifo_join(&c, PIO_FIFO_JOIN_RX);
    pio_sm_init(pio, sm, offset, &c);

    dma_channel = dma_claim_unused_channel(true);
    dma_channel_config d = dma_channel_get_default_config(dma_channel);
    channel_config_set_transfer_data_size(&d, DMA_SIZE_8);
    channel_config_set_read_increment(&d, false);
    channel_config_set_write_increment(&d, true);
    channel_config_set_dreq(&d, pio_get_dreq(pio, sm, false));
    dma_channel_configure(dma_channel, &d, buffers[0], &pio->rxf[sm], CAPTURE_BUF_BYTES, false);
    arm();

    gpio_add_raw_irq_handler(PIN_CS, cs_irq);       // raw: the Wi-Fi chip shares this interrupt
    gpio_set_irq_enabled(PIN_CS, GPIO_IRQ_EDGE_RISE, true);
    irq_set_enabled(IO_IRQ_BANK0, true);
}

bool capture_get(capture_frame_t *frame)
{
    if (!full[reading]) return false;
    __dmb();
    frame->data = buffers[reading];
    frame->length = lengths[reading];
    frame->lost_before = lost[reading];
    return true;
}

void capture_release(void)
{
    __dmb();
    full[reading] = false;
    reading = (reading + 1) % BUFFERS;
}
