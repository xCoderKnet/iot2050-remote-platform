#!/usr/bin/env bash
# IOT2050'ye agent kurulumu.
# Kullanım (IOT2050 üzerinde): sudo ./kur.sh <PLATFORM_URL> [KAYIT_ANAHTARI]
# Anahtar verilmezse stdin'den okunur (ps çıktısında görünmesin diye tercih edilir):
#   echo "<anahtar>" | sudo ./kur.sh https://panel.ornek.com
# 'iot-agent' dosyası bu betikle aynı klasörde olmalı:
#   Geliştirici PC'de: dotnet publish src/IotPlatform.Agent -c Release -r linux-arm64 -o publish/agent
set -euo pipefail
URL="${1:?Platform adresi, ör. https://panel.ornek.com}"
TOKEN="${2:-}"
[[ -n "$TOKEN" ]] || read -r TOKEN
# Kopyala-yapıştırdan gelen BOM/CR/boşlukları ayıkla
TOKEN="$(printf '%s' "$TOKEN" | tr -cd 'A-Za-z0-9_-')"
[[ -n "$TOKEN" ]] || { echo "Kayıt anahtarı boş"; exit 1; }
BURASI="$(cd "$(dirname "$0")" && pwd)"
[[ $EUID -eq 0 ]] || { echo "sudo ile çalıştırın"; exit 1; }

command -v netbird >/dev/null || curl -fsSL https://pkgs.netbird.io/install.sh | sh

install -d -m 0755 /opt/iot-agent
install -m 0755 "$BURASI/iot-agent" /opt/iot-agent/iot-agent
install -d -m 0700 /etc/iot-agent /var/lib/iot-agent
cat > /etc/iot-agent/appsettings.json <<JSON
{
  "Agent": {
    "PlatformUrl": "$URL",
    "EnrollmentToken": "$TOKEN",
    "DataDirectory": "/var/lib/iot-agent"
  }
}
JSON
chmod 0600 /etc/iot-agent/appsettings.json
install -m 0644 "$BURASI/iot-agent.service" /etc/systemd/system/iot-agent.service
systemctl daemon-reload
systemctl enable --now iot-agent

# Kayıt tamamlanınca anahtarı ayar dosyasından sil (tek kullanımlık, ama diskte kalmasın)
for _ in $(seq 1 60); do
  if [[ -s /var/lib/iot-agent/identity.json ]]; then
    sed -i 's/"EnrollmentToken": "[^"]*"/"EnrollmentToken": ""/' /etc/iot-agent/appsettings.json
    echo "Kayıt tamam, anahtar ayar dosyasından silindi."
    break
  fi
  sleep 2
done
[[ -s /var/lib/iot-agent/identity.json ]] || echo "UYARI: 2 dakikada kayıt olmadı, journalctl -u iot-agent ile kontrol edin."
echo "Kuruldu. Loglar: journalctl -u iot-agent -f"
