// SCU-LAN101 Pico firmware: a dumb pipe from the ACC socket's spectrum signals
// to the Pi 4B over USB, plus edge counts for checking the wiring.
// Copyright (C) 2026 Colin Campbell MM5AGM
// Copyright (C) 2026 Martin Bradford
// SPDX-License-Identifier: GPL-3.0-only
//
// The packet format, commands and status text are ported from Colin MM5AGM's
// Yaesu_ACC_Spectrum, firmware/src/main.cpp
// (https://github.com/mm5agm/Yaesu_ACC_Spectrum, GPL-3.0), so that his
// YaesuAccScope library reads this board unchanged. Changed for the Pico in
// December 2026.
//
// Packet = header + payload:
//   'Y' 'A'  type  flags  length (uint16 LE)  sequence (uint16 LE)
//   type 'F': a frame, exactly the bytes clocked in while CS was low
//   type 'T': status text, ASCII
//   flags bit 0: the frame filled the buffer, so it may have been cut short
//
// Commands from the Pi, one byte each, with 0.1 s of silence either side:
//   '2' or '3'  sample DATA2 as CLOCK falls (2, right for the radio) or rises
//               (3), saved in flash, then restart
//   'i'         send a status text packet
//
// Builds for the Pico 2W (RP2350, target) and the Pico 1 (RP2040, bench work).
// Keep the capture path to APIs common to both chips; CYW43 code stays behind
// CYW43_WL_GPIO_LED_PIN / PICO_CYW43_SUPPORTED.
#include <stdio.h>
#include <string.h>

#include "acc_pins.h"
#include "capture.h"
#include "edges.h"
#include "heartbeat.h"
#include "hardware/flash.h"
#include "hardware/gpio.h"
#include "hardware/watchdog.h"
#include "pico/flash.h"
#include "pico/stdio/driver.h"
#include "pico/stdio_usb.h"
#include "pico/stdlib.h"
#include "tusb.h"
#if SELF_TEST
#include "self_test.h"
#endif

#if defined(CYW43_WL_GPIO_LED_PIN)
#include "pico/cyw43_arch.h"
#endif

#define FW_VERSION "0.1.0"
#define WATCHDOG_MS 2000
#define COMMAND_QUIET_MS 100

static uint8_t spi_mode = 2;
static uint16_t seq;
static uint32_t frames, bytes_in, cut_short, not_sent;

// --- LED ---

static bool has_led;

static bool led_init(void)
{
#if defined(CYW43_WL_GPIO_LED_PIN)
    return cyw43_arch_init() == 0;
#elif defined(PICO_DEFAULT_LED_PIN)
    gpio_init(PICO_DEFAULT_LED_PIN);
    gpio_set_dir(PICO_DEFAULT_LED_PIN, GPIO_OUT);
    return true;
#else
    return false;
#endif
}

static void led_set(bool on)
{
    static int last = -1;
    if (!has_led || last == on) return;
    last = on;
#if defined(CYW43_WL_GPIO_LED_PIN)
    cyw43_arch_gpio_put(CYW43_WL_GPIO_LED_PIN, on);
#elif defined(PICO_DEFAULT_LED_PIN)
    gpio_put(PICO_DEFAULT_LED_PIN, on);
#endif
}

// --- Saved sampling mode: the last sector of flash ---

#define SETTINGS_OFFSET (PICO_FLASH_SIZE_BYTES - FLASH_SECTOR_SIZE)
static const uint8_t settings_magic[4] = {'A', 'C', 'C', '1'};

static void load_mode(void)
{
    const uint8_t *saved = (const uint8_t *)(XIP_BASE + SETTINGS_OFFSET);
    if (memcmp(saved, settings_magic, 4) == 0 && (saved[4] == 2 || saved[4] == 3))
        spi_mode = saved[4];
}

static void write_settings(void *page)
{
    flash_range_erase(SETTINGS_OFFSET, FLASH_SECTOR_SIZE);
    flash_range_program(SETTINGS_OFFSET, page, FLASH_PAGE_SIZE);
}

static bool save_mode(uint8_t mode)
{
    static uint8_t page[FLASH_PAGE_SIZE];
    memset(page, 0xff, sizeof page);
    memcpy(page, settings_magic, 4);
    page[4] = mode;
    return flash_safe_execute(write_settings, page, 500) == PICO_OK;
}

// --- Packets ---

// A packet goes out whole or not at all, and never waits. A dropped packet
// still takes a sequence number, so the Pi sees the gap. Only this code adds to
// the USB buffer, so room seen here is still there for the write.
static void send_packet(char type, uint8_t flags, const uint8_t *data, uint16_t length)
{
    const uint8_t h[8] = {'Y', 'A', (uint8_t)type, flags,
                          (uint8_t)length, (uint8_t)(length >> 8),
                          (uint8_t)seq, (uint8_t)(seq >> 8)};
    seq++;
    if (!stdio_usb_connected() || tud_cdc_write_available() < sizeof h + length)
    {
        not_sent++;
        return;
    }
    stdio_usb.out_chars((const char *)h, sizeof h);
    if (length) stdio_usb.out_chars((const char *)data, length);
}

static void send_text(const char *text)
{
    send_packet('T', 0, (const uint8_t *)text, (uint16_t)strlen(text));
}

static void send_status(void)
{
    char s[320];
    int n = snprintf(s, sizeof s,
                     "ACC pipe: version %s, SPI mode %u, frames %lu, bytes %lu, cut short %lu, "
                     "not sent %lu, DATA1 %d, up %lu s, "
                     "heartbeats %lu %s, %sedges/s",
                     FW_VERSION, spi_mode, (unsigned long)frames, (unsigned long)bytes_in,
                     (unsigned long)cut_short, (unsigned long)not_sent, gpio_get(PIN_DATA1),
                     (unsigned long)(to_ms_since_boot(get_absolute_time()) / 1000),
                     (unsigned long)heartbeat_count(), heartbeat_linked() ? "linked" : "not linked",
                     SELF_TEST ? "self-test, " : "");
    for (int i = 0; i < EDGE_INPUTS && n > 0 && n < (int)sizeof s; i++)
        n += snprintf(s + n, sizeof s - n, " %s %lu", edge_names[i],
                      (unsigned long)edges_per_second(i));
    send_text(s);
}

static void run_command(int c)
{
    if (c == 'i')
    {
        send_status();
    }
    else if (c == '2' || c == '3')
    {
        char s[64];
        bool saved = save_mode((uint8_t)(c - '0'));
        snprintf(s, sizeof s, saved ? "ACC pipe: SPI mode %c saved, restarting"
                                    : "ACC pipe: SPI mode %c could not be saved", c);
        send_text(s);
        if (!saved) return;
        sleep_ms(200);      // let the text out
        watchdog_reboot(0, 0, 0);
        while (true) tight_loop_contents();
    }
}

// A command counts only on its own, with silence either side. When Linux opens
// the port it echoes what it receives until the program turns that off, so our
// own frames can come back to us, '2's and '3's among them.
static void handle_commands(uint32_t now)
{
    static uint32_t last_ms;    // when the last byte came
    static int waiting = -1;    // a byte that had silence before it
    int c;
    while ((c = getchar_timeout_us(0)) >= 0)
    {
        waiting = waiting < 0 && now - last_ms >= COMMAND_QUIET_MS ? c : -1;
        last_ms = now;
    }
    if (waiting >= 0 && now - last_ms >= COMMAND_QUIET_MS)
    {
        c = waiting;
        waiting = -1;
        run_command(c);
    }
}

// --- Main ---

static void pins_init(void)
{
    const uint pins[] = {PIN_CLK, PIN_CS, PIN_DATA2, PIN_DATA1, PIN_CNT_RX, PIN_CNT_TX};
    for (uint i = 0; i < count_of(pins); i++)
    {
        gpio_init(pins[i]);     // an input
        gpio_disable_pulls(pins[i]);
    }
    // CS alone gets the weak pull-up, so noise on an unplugged input isn't taken
    // for frames. It's far too weak to trouble the radio's output.
    gpio_pull_up(PIN_CS);
}

int main(void)
{
    pins_init();
    stdio_init_all();
    has_led = led_init();
    load_mode();

    edges_start();
#if SELF_TEST
    self_test_start();          // after the counters, to take three of their pins
#endif
    heartbeat_start();
    capture_start(spi_mode == 2);
    watchdog_enable(WATCHDOG_MS, true);

    uint32_t last_frame_ms = 0, last_tick_ms = 0, last_status_ms = 0;
    bool streaming = false;
    while (true)
    {
        watchdog_update();
        uint32_t now = to_ms_since_boot(get_absolute_time());

        // Ask the radio to stream only while there's a Pi to send it to.
        heartbeat_link(stdio_usb_connected());

        capture_frame_t f;
        while (capture_get(&f))
        {
            seq += (uint16_t)f.lost_before;
            not_sent += f.lost_before;
            bool cut = f.length >= CAPTURE_BUF_BYTES;
            if (cut) cut_short++;
            frames++;
            bytes_in += f.length;
            send_packet('F', cut ? 1 : 0, f.data, (uint16_t)f.length);
            capture_release();
            last_frame_ms = now;
            streaming = true;
            led_set(frames % 50 < 25);      // one second on, one off at 25 frames/s
        }
        if (streaming && now - last_frame_ms > 1000) streaming = false;
        if (!streaming) led_set(true);      // steady: no frames

        if (now - last_tick_ms >= 1000)
        {
            last_tick_ms += 1000;
            edges_tick();
#if SELF_TEST
            self_test_heartbeat();
            self_test_edges();
#endif
        }
        if (now - last_status_ms >= 5000)
        {
            last_status_ms = now;
            send_status();
#if SELF_TEST
            send_text(self_test_text());
#endif
        }
        handle_commands(now);
    }
}
