cmake_minimum_required(VERSION 3.13)

set(PICO_BOARD pico2_w CACHE STRING "Board type")

# Machine-specific locations come from environment variables only (see the root README).
# PICO_SDK_PATH       - root of the Pico SDK checkout (required)
# PICO_TOOLCHAIN_PATH - Arm GCC toolchain folder (optional if arm-none-eabi-gcc is on PATH)
if(NOT DEFINED ENV{PICO_SDK_PATH})
    message(FATAL_ERROR "PICO_SDK_PATH is not set. Point it at your Pico SDK folder.")
endif()
file(TO_CMAKE_PATH "$ENV{PICO_SDK_PATH}" PICO_SDK_PATH)
include(${PICO_SDK_PATH}/external/pico_sdk_import.cmake)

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
