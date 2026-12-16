// SCU-LAN101 Pico firmware: the heartbeat link, ACC pin 12 back to pin 11.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// Once a second the radio sends "alive" and a zero byte on pin 12, and streams
// its scope only while it hears that come back on pin 11. Colin MM5AGM's build
// links the two with a wire. Here a PIO state machine copies one to the other,
// so the link can be off: then pin 11 is left alone and the radio stops
// streaming by itself after two or three seconds. The same happens if the Pico
// resets or loses power.
//
// The copy is high only while the radio holds pin 12 high, so a radio that is
// switched off isn't fed through pin 11.
#include "heartbeat.h"

#include "acc.pio.h"
#include "acc_pins.h"
#include "hardware/gpio.h"
#include "hardware/irq.h"
#include "hardware/pio.h"
#include "pico/time.h"

// A burst lasts about 0.5 ms and they come once a second.
#define QUIET_US 100000

static PIO pio;
static uint sm;
static bool linked;
static volatile uint32_t count;

static void heartbeat_irq(void)
{
    static uint32_t last_us;
    if (!(gpio_get_irq_event_mask(PIN_CNT_TX) & GPIO_IRQ_EDGE_FALL)) return;
    gpio_acknowledge_irq(PIN_CNT_TX, GPIO_IRQ_EDGE_FALL);
    uint32_t now = time_us_32();
    if (now - last_us > QUIET_US) count++;
    last_us = now;
}

void heartbeat_start(void)
{
    uint offset;
    hard_assert(pio_claim_free_sm_and_add_program(&heartbeat_link_program, &pio, &sm, &offset));
    pio_sm_config c = heartbeat_link_program_get_default_config(offset);
    sm_config_set_in_pins(&c, PIN_CNT_TX);
    sm_config_set_out_pins(&c, PIN_CNT_RX, 1);
    pio_sm_init(pio, sm, offset, &c);
    pio_sm_set_consecutive_pindirs(pio, sm, PIN_CNT_RX, 1, false);
    pio_gpio_init(pio, PIN_CNT_RX);
    pio_sm_set_enabled(pio, sm, true);

    gpio_add_raw_irq_handler(PIN_CNT_TX, heartbeat_irq);
    gpio_set_irq_enabled(PIN_CNT_TX, GPIO_IRQ_EDGE_FALL, true);
    irq_set_enabled(IO_IRQ_BANK0, true);
}

void heartbeat_link(bool on)
{
    if (on == linked) return;
    linked = on;
    pio_sm_set_enabled(pio, sm, false);
    pio_sm_set_consecutive_pindirs(pio, sm, PIN_CNT_RX, 1, on);
    pio_sm_set_enabled(pio, sm, true);
}

bool heartbeat_linked(void)
{
    return linked;
}

uint32_t heartbeat_count(void)
{
    return count;
}
