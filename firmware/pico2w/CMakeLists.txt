cmake_minimum_required(VERSION 3.13)

set(PICO_BOARD pico2_w CACHE STRING "Board type")

# Requires PICO_SDK_PATH, or the Pico VS Code extension
include($ENV{PICO_SDK_PATH}/external/pico_sdk_import.cmake)

project(scu_lan101_pico C CXX ASM)
set(CMAKE_C_STANDARD 11)
set(CMAKE_CXX_STANDARD 17)

pico_sdk_init()

add_executable(scu_lan101_pico
    src/main.c
)

target_link_libraries(scu_lan101_pico
    pico_stdlib
)

pico_enable_stdio_usb(scu_lan101_pico 1)
pico_enable_stdio_uart(scu_lan101_pico 0)
pico_add_extra_outputs(scu_lan101_pico)
