# Machine-specific settings for SCU-LAN101 (Pi 4B / Linux).
# Copy to tools/env.local.sh (git-ignored), edit, then:  . tools/env.local.sh
# Firmware build on Linux, if done here:
# export PICO_SDK_PATH=<path to pico-sdk>
# export PICO_BOARD=pico          # Pico 1 (RP2040); default is pico2_w
export SCULAN101_CAT_PORT=/dev/ttyUSB0
export SCULAN101_CAT_BAUD=38400
export SCULAN101_AUDIO_DEVICE=hw:1,0
# The name under /dev/serial/by-id stays the same when the Pico is plugged in again.
export SCULAN101_PICO_PORT=/dev/serial/by-id/usb-Raspberry_Pi_Pico_<serial number>-if00
# export SCULAN101_LISTEN_PORT=
# export SCULAN101_WEB_PORT=8080
# export SCULAN101_RIGCTL_PORT=4532
# export SCULAN101_RAW_CAT_PORT=4534
# Where the server keeps the dashboard's password. The default is ~/.local/share/sculan101.
# export SCULAN101_DATA_FOLDER=
# Transmit starts locked unless this is exactly 1. See docs/transmit.md first.
# export SCULAN101_TX_ENABLE=1
# export SCULAN101_TX_MAX_WATTS=5
# export SCULAN101_TX_MAX_SECONDS=20
# While long transmissions are allowed from the dashboard, for WSPR:
# export SCULAN101_TX_LONG_SECONDS=180
# export SCULAN101_TX_AUDIO_DEVICE=hw:1,0
# PSU power control, TP-Link Tapo smart sockets only. Don't put these here: the password belongs in
# ~/.config/sculan101/tapo.env (mode 600), which the service reads. See docs/psu-power-control.md.
# SCULAN101_TAPO_USER=<Tapo account e-mail>
# SCULAN101_TAPO_PASSWORD=<Tapo account password>
# SCULAN101_TAPO_HOST=<strip's IP address>
# SCULAN101_TAPO_SOCKET=<socket name, as in the Tapo app>
