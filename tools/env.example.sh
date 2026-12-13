# Machine-specific settings for SCU-LAN101 (Pi 4B / Linux).
# Copy to tools/env.local.sh (git-ignored), edit, then:  . tools/env.local.sh
# Firmware build on Linux, if done here:
# export PICO_SDK_PATH=<path to pico-sdk>
# export PICO_BOARD=pico          # Pico 1 (RP2040); default is pico2_w
export SCULAN101_CAT_PORT=/dev/ttyUSB0
export SCULAN101_CAT_BAUD=38400
export SCULAN101_AUDIO_DEVICE=hw:1,0
export SCULAN101_PICO_PORT=/dev/ttyACM0
# export SCULAN101_LISTEN_PORT=
# export SCULAN101_WEB_PORT=8080
# export SCULAN101_RIGCTL_PORT=4532
