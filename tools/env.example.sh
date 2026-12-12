# Machine-specific settings for SCU-LAN101 (Pi 4B / Linux).
# Copy to tools/env.local.sh (git-ignored), edit, then:  . tools/env.local.sh
export SCULAN101_CAT_PORT=/dev/ttyUSB0
export SCULAN101_CAT_BAUD=38400
export SCULAN101_AUDIO_DEVICE=hw:1,0
export SCULAN101_PICO_PORT=/dev/ttyACM0
# export SCULAN101_LISTEN_PORT=
