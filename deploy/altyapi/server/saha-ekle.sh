#!/usr/bin/env bash
# Yeni saha (IOT2050) için MQTT kullanıcısı oluşturur. Saha sadece iot/<saha-kodu>/# konusuna yazabilir.
# Kullanım: sudo ./saha-ekle.sh saha01
set -euo pipefail
SAHA="${1:?Saha kodu verin (ör. saha01). Sadece harf, rakam, tire.}"
[[ "$SAHA" =~ ^[a-z0-9-]+$ ]] || { echo "Geçersiz saha kodu"; exit 1; }
cd "$(dirname "$0")/stack"
PAROLA="$(openssl rand -hex 16)"
docker exec mosquitto mosquitto_passwd -b /mosquitto/config/passwd "$SAHA" "$PAROLA"
docker exec mosquitto chown mosquitto:mosquitto /mosquitto/config/passwd
docker exec mosquitto chmod 0700 /mosquitto/config/passwd
docker kill -s HUP mosquitto >/dev/null
echo "Saha: $SAHA"
echo "MQTT kullanıcı: $SAHA"
echo "MQTT parola:    $PAROLA"
echo "Bu iki değeri IOT2050 üzerindeki /etc/iot2050-gw/iot2050.conf dosyasına yazın (SAHA_KODU, MQTT_PAROLA)."
