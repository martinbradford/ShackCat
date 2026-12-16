// SCU-LAN101 Pico firmware: simulated radio, for testing without one.
// SPDX-License-Identifier: GPL-3.0-or-later
//
// A second state machine drives CS, CLOCK and DATA2 with the radio's timing,
// and the capture reads the same pins, so no jumper wires are needed. Frame n
// holds n (uint32 LE) and then pseudo-random bytes made from n, which
// tools/check_pico_capture.py makes again to compare.
#include "self_test.h"

#include "acc.pio.h"
#include "acc_pins.h"
#include "hardware/clocks.h"
#include "hardware/dma.h"
#include "hardware/gpio.h"
#include "hardware/pio.h"
#include "pico/time.h"
#include <stdio.h>

#define FRAME_BYTES 4096
#define HEARTBEAT_BIT_NS 8490
#define CYCLES_PER_SECOND (4 * 1970000)

static uint32_t words[1 + FRAME_BYTES / 4];     // the length less one, then the frame
static uint32_t frame_number;
static int dma_channel;
static repeating_timer_t timer;
static uint32_t echo_good, echo_bad;

static bool next_frame(repeating_timer_t *t)
{
    (void)t;
    if (dma_channel_is_busy(dma_channel)) return true;
    uint32_t x = (frame_number + 1) * 2654435761u;
    if (x == 0) x = 1;
    words[1] = frame_number++;
    for (uint i = 2; i < count_of(words); i++)
    {
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        words[i] = x;
    }
    dma_channel_transfer_from_buffer_now(dma_channel, words, count_of(words));
    return true;
}

void self_test_heartbeat(void)
{
    static const char text[6] = "alive";    // and its zero byte
    uint64_t start = time_us_64();
    uint32_t bit = 0;
    for (uint i = 0; i < sizeof text; i++)
    {
        uint32_t levels = ((uint32_t)(uint8_t)text[i] << 1) | 0x200;    // start, 8 data, stop
        for (uint b = 0; b < 10; b++)
        {
            bool level = (levels >> b) & 1;
            gpio_put(PIN_CNT_TX, level);
            bit++;
            busy_wait_until(from_us_since_boot(start + bit * HEARTBEAT_BIT_NS / 1000));
            if (gpio_get(PIN_CNT_RX) == level) echo_good++;
            else echo_bad++;
        }
    }
}

void self_test_edges(void)
{
    // The pin stays with the PWM counter, as an input; only its output is forced.
    for (uint i = 0; i < SELF_TEST_EDGES; i++)
    {
        gpio_set_outover(PIN_DATA1, GPIO_OVERRIDE_HIGH);
        gpio_set_outover(PIN_DATA1, GPIO_OVERRIDE_LOW);
    }
}

// Not "ACC pipe:", or YaesuAccScope would take it for the status text.
const char *self_test_text(void)
{
    static char s[80];
    snprintf(s, sizeof s, "Self-test: heartbeat bits echoed %lu, wrong %lu",
             (unsigned long)echo_good, (unsigned long)echo_bad);
    return s;
}

void self_test_start(void)
{
    gpio_put(PIN_CNT_TX, true);             // idles high, as on the radio
    gpio_set_dir(PIN_CNT_TX, GPIO_OUT);
    gpio_set_outover(PIN_DATA1, GPIO_OVERRIDE_LOW);
    gpio_set_oeover(PIN_DATA1, GPIO_OVERRIDE_HIGH);

    PIO pio;
    uint sm, offset;
    hard_assert(pio_claim_free_sm_and_add_program(&acc_source_program, &pio, &sm, &offset));

    pio_sm_config c = acc_source_program_get_default_config(offset);
    sm_config_set_out_pins(&c, PIN_DATA2, 1);
    sm_config_set_set_pins(&c, PIN_CS, 1);
    sm_config_set_sideset_pins(&c, PIN_CLK);
    sm_config_set_out_shift(&c, false, true, 32);   // most significant bit first
    sm_config_set_fifo_join(&c, PIO_FIFO_JOIN_TX);
    sm_config_set_clkdiv(&c, (float)clock_get_hz(clk_sys) / CYCLES_PER_SECOND);

    uint32_t mask = (1u << PIN_CLK) | (1u << PIN_CS) | (1u << PIN_DATA2);
    pio_sm_set_pins_with_mask(pio, sm, 1u << PIN_CS, mask);
    pio_sm_set_pindirs_with_mask(pio, sm, mask, mask);
    pio_gpio_init(pio, PIN_CS);
    pio_gpio_init(pio, PIN_CLK);
    pio_gpio_init(pio, PIN_DATA2);
    pio_sm_init(pio, sm, offset, &c);
    pio_sm_set_enabled(pio, sm, true);

    words[0] = __builtin_bswap32(FRAME_BYTES - 1);
    dma_channel = dma_claim_unused_channel(true);
    dma_channel_config d = dma_channel_get_default_config(dma_channel);
    channel_config_set_transfer_data_size(&d, DMA_SIZE_32);
    channel_config_set_bswap(&d, true);             // so bytes go out in memory order
    channel_config_set_dreq(&d, pio_get_dreq(pio, sm, true));
    dma_channel_configure(dma_channel, &d, &pio->txf[sm], words, 0, false);

    add_repeating_timer_ms(-40, next_frame, NULL, &timer);
}
