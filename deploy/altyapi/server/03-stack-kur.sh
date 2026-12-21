#!/usr/bin/env bash
# VPS: Guacamole (tarayıcıdan erişim), MQTT + InfluxDB + Grafana (veri), FileBrowser (dosya) kurar.
# Önce 01 ve 02 çalışmış olmalı. Kullanım: sudo ./03-stack-kur.sh
set -euo pipefail
cd "$(dirname "$0")/stack"

docker network inspect netbird_netbird >/dev/null 2>&1 \
  || { echo "netbird_netbird ağı yok. Önce 01-netbird-kur.sh çalıştırın."; exit 1; }

rastgele() { openssl rand -hex 24; }

if [[ ! -f .env ]]; then
  cp .env.example .env
  sed -i "s/^POSTGRES_PASSWORD=.*/POSTGRES_PASSWORD=$(rastgele)/" .env
  sed -i "s/^INFLUX_PASSWORD=.*/INFLUX_PASSWORD=$(rastgele)/" .env
  sed -i "s/^INFLUX_TOKEN=.*/INFLUX_TOKEN=$(rastgele)/" .env
  sed -i "s/^GRAFANA_ADMIN_PASSWORD=.*/GRAFANA_ADMIN_PASSWORD=$(rastgele)/" .env
  sed -i "s/^MQTT_TELEGRAF_PASSWORD=.*/MQTT_TELEGRAF_PASSWORD=$(rastgele)/" .env
  echo ">> .env oluşturuldu. BASE_DOMAIN değerini düzenleyip betiği tekrar çalıştırın."
  exit 0
fi
# shellcheck disable=SC1091
source .env
[[ "$BASE_DOMAIN" == "ornek.com" ]] && { echo ".env içinde BASE_DOMAIN'i değiştirin."; exit 1; }

mkdir -p initdb recordings
# Guacamole kayıt klasörü: guacd yazar, web uygulaması okur
chmod 1777 recordings
if [[ ! -s initdb/01-guacamole-schema.sql ]]; then
  echo ">> Guacamole veritabanı şeması üretiliyor"
  docker run --rm "guacamole/guacamole:${GUACAMOLE_VERSION}" /opt/guacamole/bin/initdb.sh --postgresql > initdb/01-guacamole-schema.sql
fi

# Mosquitto parola dosyası (telegraf kullanıcısı)
touch mosquitto/passwd
docker run --rm -v "$PWD/mosquitto:/mosquitto/config" eclipse-mosquitto:2 \
  mosquitto_passwd -b /mosquitto/config/passwd telegraf "$MQTT_TELEGRAF_PASSWORD"
# Mosquitto konteyneri uid 1883 ile çalışır
chown 1883:1883 mosquitto/passwd mosquitto/acl
chmod 0700 mosquitto/passwd mosquitto/acl

docker compose up -d
echo
echo "Hazır:"
echo "  Tarayıcıdan erişim (Guacamole): https://erisim.${BASE_DOMAIN}   ilk giriş guacadmin / guacadmin  -> HEMEN DEĞİŞTİRİN"
echo "  Grafana:                         https://grafana.${BASE_DOMAIN}  admin / (.env GRAFANA_ADMIN_PASSWORD)"
echo "  Dosya merkezi (FileBrowser):     https://dosya.${BASE_DOMAIN}    ilk parola: docker logs filebrowser"
echo "Saha eklemek için: ./saha-ekle.sh <saha-kodu>"
