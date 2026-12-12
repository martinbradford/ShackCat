// SCU-LAN101 Pico 2W firmware: placeholder entry point.
#include <stdio.h>
#include "pico/stdlib.h"

int main(void)
{
    stdio_init_all();

    while (true)
    {
        // TODO: capture ACC spectrum data and forward it to the Pi 4B
        printf("SCU-LAN101 Pico: not yet implemented\n");
        sleep_ms(1000);
    }
}
