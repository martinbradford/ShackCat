cmake_minimum_required(VERSION 3.13)

# Machine-specific settings come from environment variables only (see the root README).
# PICO_SDK_PATH       - root of the Pico SDK checkout (required)
# PICO_TOOLCHAIN_PATH - Arm GCC toolchain folder (optional if arm-none-eabi-gcc is on PATH)
# PICO_BOARD          - pico2_w (default, the target) or pico (Pico 1, RP2040, for early bench work)
#                       -DPICO_BOARD=... on the command line overrides the environment.
if(NOT DEFINED PICO_BOARD)
    if(DEFINED ENV{PICO_BOARD})
        set(PICO_BOARD $ENV{PICO_BOARD})
    else()
        set(PICO_BOARD pico2_w)
    endif()
endif()
set(PICO_BOARD ${PICO_BOARD} CACHE STRING "Board type" FORCE)
message(STATUS "SCU-LAN101 firmware board: ${PICO_BOARD}")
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

# The LED on Pico W / Pico 2W boards hangs off the CYW43 Wi-Fi chip. Anything
# that needs the CYW43 must stay inside this condition so plain Pico boards build.
if(PICO_CYW43_SUPPORTED)
    target_link_libraries(scu_lan101_pico pico_cyw43_arch_none)
endif()

pico_enable_stdio_usb(scu_lan101_pico 1)
pico_enable_stdio_uart(scu_lan101_pico 0)
pico_add_extra_outputs(scu_lan101_pico)
