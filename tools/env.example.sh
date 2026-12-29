# Machine-specific settings for ShackCat (Pi 4B / Linux).
# Copy to tools/env.local.sh (git-ignored), edit, then:  . tools/env.local.sh
# Firmware build on Linux, if done here:
# export PICO_SDK_PATH=<path to pico-sdk>
# export PICO_BOARD=pico          # Pico 1 (RP2040); default is pico2_w
export SHACKCAT_CAT_PORT=/dev/ttyUSB0
export SHACKCAT_CAT_BAUD=38400
export SHACKCAT_CAT_POLLING=0            # 1: ask the radio for its status all the time
export SHACKCAT_AUDIO_DEVICE=hw:1,0
# The name under /dev/serial/by-id stays the same when the Pico is plugged in again.
export SHACKCAT_PICO_PORT=/dev/serial/by-id/usb-Raspberry_Pi_Pico_<serial number>-if00
# With the Pico on the GPIO header instead (docs/pico-board-wiring.md):
# export SHACKCAT_PICO_PORT=/dev/ttyAMA3
# export SHACKCAT_PICO_LINK=serial
# export SHACKCAT_LISTEN_PORT=
# export SHACKCAT_WEB_PORT=8080
# export SHACKCAT_RIGCTL_PORT=4532
# export SHACKCAT_RAW_CAT_PORT=4534
# Where the server keeps the dashboard's password. The default is ~/.local/share/shackcat.
# export SHACKCAT_DATA_FOLDER=
# Transmit starts locked unless this is exactly 1. See docs/transmit.md first.
# export SHACKCAT_TX_ENABLE=1
# export SHACKCAT_TX_MAX_WATTS=5
# export SHACKCAT_TX_MAX_SECONDS=20
# While long transmissions are allowed from the dashboard, for WSPR:
# export SHACKCAT_TX_LONG_SECONDS=180
# export SHACKCAT_TX_AUDIO_DEVICE=hw:1,0
# PSU power control, TP-Link Tapo smart sockets only. Don't put these here: the password belongs in
# ~/.config/shackcat/tapo.env (mode 600), which the service reads. See docs/psu-power-control.md.
# SHACKCAT_TAPO_USER=<Tapo account e-mail>
# SHACKCAT_TAPO_PASSWORD=<Tapo account password>
# SHACKCAT_TAPO_HOST=<strip's IP address>
# SHACKCAT_TAPO_SOCKET=<socket name, as in the Tapo app>
