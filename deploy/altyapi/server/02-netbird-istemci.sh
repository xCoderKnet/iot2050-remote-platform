#!/usr/bin/env bash
# VPS'i de NetBird ağına üye yapar. Böylece Guacamole sahalara, sahalar da MQTT'ye tünelden erişir.
# Kullanım: sudo NETBIRD_DOMAIN=nb.ornek.com SETUP_KEY=XXXX ./02-netbird-istemci.sh
set -euo pipefail
: "${NETBIRD_DOMAIN:?}"; : "${SETUP_KEY:?Panelden 'merkez-sunucu' grubu için setup key oluşturun}"
command -v netbird >/dev/null || curl -fsSL https://pkgs.netbird.io/install.sh | sh
netbird up --management-url "https://${NETBIRD_DOMAIN}" --setup-key "$SETUP_KEY" --hostname merkez-sunucu
sleep 3
netbird status
echo
echo "Bu sunucunun NetBird IP'si (IOT2050 config'inde MERKEZ_NB_IP olarak kullanın):"
ip -4 -o addr show wt0 | awk '{print $4}' | cut -d/ -f1
