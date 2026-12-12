// SCU-LAN101 Pico firmware: placeholder entry point.
// Builds for the Pico 2W (RP2350, target) and the Pico 1 (RP2040, bench work).
// Keep the capture path to APIs common to both chips; CYW43 code stays behind
// CYW43_WL_GPIO_LED_PIN / PICO_CYW43_SUPPORTED.
#include <stdio.h>
#include "pico/stdlib.h"

#if defined(CYW43_WL_GPIO_LED_PIN)
#include "pico/cyw43_arch.h"
#endif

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
#if defined(CYW43_WL_GPIO_LED_PIN)
    cyw43_arch_gpio_put(CYW43_WL_GPIO_LED_PIN, on);
#elif defined(PICO_DEFAULT_LED_PIN)
    gpio_put(PICO_DEFAULT_LED_PIN, on);
#else
    (void)on;
#endif
}

int main(void)
{
    stdio_init_all();
    bool has_led = led_init();
    bool on = false;

    while (true)
    {
        // TODO: capture ACC spectrum data and forward it to the Pi 4B
        printf("SCU-LAN101 Pico (%s): not yet implemented!!\n", PICO_BOARD);
        if (has_led)
        {
            on = !on;
            led_set(on);
        }
        sleep_ms(1000);
    }
}
