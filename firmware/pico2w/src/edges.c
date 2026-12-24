// SCU-LAN101 Pico firmware: rising edges per second on each ACC input.
// Copyright (C) 2026 Colin Campbell MM5AGM
// Copyright (C) 2026 Martin Bradford
// SPDX-License-Identifier: GPL-3.0-only
//
// For checking the wiring, as Colin MM5AGM does in Yaesu_ACC_Spectrum
// (firmware/src/main.cpp, https://github.com/mm5agm/Yaesu_ACC_Spectrum,
// GPL-3.0). Changed in December 2026 to use the Pico's PWM counters in place of
// the ESP32's pulse counter. PIO still reads the pins alongside.
#include "edges.h"

#include "acc_pins.h"
#include "hardware/gpio.h"
#include "hardware/pwm.h"
#include "pico/time.h"

const char *const edge_names[EDGE_INPUTS] = {"CS", "CLOCK", "DATA2", "DATA1"};
static const uint pins[EDGE_INPUTS] = {PIN_CS, PIN_CLK, PIN_DATA2, PIN_DATA1};

static volatile uint32_t totals[EDGE_INPUTS];
static uint16_t last_count[EDGE_INPUTS];
static uint32_t last_total[EDGE_INPUTS], per_second[EDGE_INPUTS];
static repeating_timer_t timer;

// The counters are 16 bits. In 10 ms the 2 MHz clock gives about 8200 edges.
static bool sample(repeating_timer_t *t)
{
    (void)t;
    for (int i = 0; i < EDGE_INPUTS; i++)
    {
        uint16_t count = pwm_get_counter(pwm_gpio_to_slice_num(pins[i]));
        totals[i] += (uint16_t)(count - last_count[i]);
        last_count[i] = count;
    }
    return true;
}

void edges_start(void)
{
    for (int i = 0; i < EDGE_INPUTS; i++)
    {
        pwm_config c = pwm_get_default_config();
        pwm_config_set_clkdiv_mode(&c, PWM_DIV_B_RISING);
        pwm_init(pwm_gpio_to_slice_num(pins[i]), &c, true);
        gpio_set_function(pins[i], GPIO_FUNC_PWM);  // a B pin in this mode is an input
    }
    add_repeating_timer_ms(-10, sample, NULL, &timer);
}

void edges_tick(void)
{
    for (int i = 0; i < EDGE_INPUTS; i++)
    {
        uint32_t total = totals[i];
        per_second[i] = total - last_total[i];
        last_total[i] = total;
    }
}

uint32_t edges_per_second(int input)
{
    return per_second[input];
}
