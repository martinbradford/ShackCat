cmake_minimum_required(VERSION 3.13)

# Machine-specific settings come from environment variables only (see the root README).
# PICO_SDK_PATH       - root of the Pico SDK checkout (required)
# PICO_TOOLCHAIN_PATH - Arm GCC toolchain folder (optional if arm-none-eabi-gcc is on PATH)
# PICO_BOARD          - pico2_w (default), pico2 (no wireless, for the finished unit), or pico / pico_w
#                       (Pico 1, RP2040, for bench work)
#                       -DPICO_BOARD=... on the command line overrides the environment.
if(NOT DEFINED PICO_BOARD)
    if(DEFINED ENV{PICO_BOARD})
        set(PICO_BOARD $ENV{PICO_BOARD})
    else()
        set(PICO_BOARD pico2_w)
    endif()
endif()
set(PICO_BOARD ${PICO_BOARD} CACHE STRING "Board type" FORCE)
message(STATUS "ShackCat firmware board: ${PICO_BOARD}")
if(NOT DEFINED ENV{PICO_SDK_PATH})
    message(FATAL_ERROR "PICO_SDK_PATH is not set. Point it at your Pico SDK folder.")
endif()
file(TO_CMAKE_PATH "$ENV{PICO_SDK_PATH}" PICO_SDK_PATH)
include(${PICO_SDK_PATH}/external/pico_sdk_import.cmake)

project(shackcat_pico C CXX ASM)
set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)

pico_sdk_init()

# shackcat_pico     - the firmware
# shackcat_selftest - the same, capturing a simulated radio it makes itself. It
#                       DRIVES the ACC pins: never run it wired to the radio.
foreach(target shackcat_pico shackcat_selftest)
    add_executable(${target}
        src/main.c
        src/capture.c
        src/edges.c
        src/heartbeat.c
        src/packet_crc.c
        src/serial_link.c
    )
    pico_generate_pio_header(${target} ${CMAKE_CURRENT_LIST_DIR}/src/acc.pio)

    target_compile_options(${target} PRIVATE
        $<$<COMPILE_LANGUAGE:C>:-Wall>
    )
    target_compile_definitions(${target} PRIVATE
        # Room for three whole frames, so a slow moment on the Pi doesn't lose one.
        CFG_TUD_CDC_TX_BUFSIZE=16384
        # Colin's YaesuAccScope opens the port with DTR off; send regardless.
        PICO_STDIO_USB_CONNECTION_WITHOUT_DTR=1
    )
    target_link_libraries(${target}
        pico_stdlib
        pico_flash
        hardware_dma
        hardware_flash
        hardware_pio
        hardware_pwm
        hardware_uart
        hardware_watchdog
    )

    # The LED on Pico W / Pico 2W boards hangs off the CYW43 Wi-Fi chip. Anything
    # that needs the CYW43 must stay inside this condition so plain Pico boards build.
    if(PICO_CYW43_SUPPORTED)
        target_link_libraries(${target} pico_cyw43_arch_none)
    endif()

    pico_enable_stdio_usb(${target} 1)
    pico_enable_stdio_uart(${target} 0)
    pico_add_extra_outputs(${target})
endforeach()

target_compile_definitions(shackcat_pico PRIVATE SELF_TEST=0)
target_compile_definitions(shackcat_selftest PRIVATE SELF_TEST=1)
target_sources(shackcat_selftest PRIVATE src/self_test.c)
