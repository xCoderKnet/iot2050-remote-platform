#!/usr/bin/env bash
# Fabrika onay anahtarı: dijital giriş kapalıyken NetBird tüneli kapalı tutulur.
set -uo pipefail
# shellcheck disable=SC1091
source /etc/iot2050-gw/iot2050.conf

oku() {
  if gpioget --version 2>/dev/null | grep -qE 'v2\.'; then
    gpioget --numeric -c "$ONAY_GPIOCHIP" "$ONAY_HAT"
  else
    gpioget "$ONAY_GPIOCHIP" "$ONAY_HAT"
  fi
}

onceki=""
while true; do
  deger="$(oku 2>/dev/null | tr -d '[:space:]')"
  if [[ "$deger" == "$ONAY_AKTIF" ]]; then durum=acik; else durum=kapali; fi
  if [[ "$durum" != "$onceki" ]]; then
    if [[ "$durum" == acik ]]; then
      logger -t iot2050-onay "Onay anahtari ACIK: uzak erisim baslatiliyor"
      netbird up >/dev/null 2>&1
    else
      logger -t iot2050-onay "Onay anahtari KAPALI: uzak erisim kapatiliyor"
      netbird down >/dev/null 2>&1
    fi
    onceki="$durum"
  fi
  sleep 2
done
