#!/usr/bin/env bash
# VPS: MQTT (1883) sadece NetBird tünelinden (wt0) erişilebilir olsun.
# Diğer portlara dokunmaz (80/443/3478 Docker tarafından yönetilir).
set -euo pipefail
cat > /etc/nftables.d-iot-merkez.nft <<'NFT'
table inet iot_merkez {
  chain input {
    type filter hook input priority -10; policy accept;
    tcp dport 1883 iifname != { "lo", "wt0" } drop
    tcp dport 8086 iifname != "lo" drop
  }
}
NFT
nft delete table inet iot_merkez 2>/dev/null || true
nft -f /etc/nftables.d-iot-merkez.nft
# Açılışta yükle
cat > /etc/systemd/system/iot-merkez-fw.service <<'UNIT'
[Unit]
Description=IOT merkez guvenlik duvari (MQTT sadece tunelden)
After=network-pre.target
[Service]
Type=oneshot
ExecStart=/bin/sh -c 'nft delete table inet iot_merkez 2>/dev/null; nft -f /etc/nftables.d-iot-merkez.nft'
RemainAfterExit=yes
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable --now iot-merkez-fw.service
echo "Tamam: 1883 sadece wt0, 8086 sadece localhost."
