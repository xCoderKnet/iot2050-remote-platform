#!/usr/bin/env bash
# IOT2050 saha ağ geçidi kurulumu (SiteManager karşılığı)
# Desteklenen: Siemens IOT2050 Example Image / Industrial OS (Debian tabanlı, arm64)
# Kullanım: sudo ./kurulum.sh [iot2050.conf]
set -euo pipefail

BURASI="$(cd "$(dirname "$0")" && pwd)"
CONF_KAYNAK="${1:-$BURASI/iot2050.conf}"
CONF=/etc/iot2050-gw/iot2050.conf
[[ $EUID -eq 0 ]] || { echo "root olarak çalıştırın (sudo)"; exit 1; }
[[ -f "$CONF_KAYNAK" ]] || { echo "Ayar dosyası yok: $CONF_KAYNAK (iot2050.conf.example'dan kopyalayın)"; exit 1; }

install -d -m 0750 /etc/iot2050-gw
[[ "$CONF_KAYNAK" -ef "$CONF" ]] || install -m 0600 "$CONF_KAYNAK" "$CONF"
# shellcheck disable=SC1090
source "$CONF"

adim() { echo; echo "==> $*"; }

adim "Paketler"
apt-get update
DEBIAN_FRONTEND=noninteractive apt-get install -y curl nftables mosquitto gpiod rsync openssh-server

adim "Makine ağı portu ($LAN_IF = $LAN_IP)"
# NetworkManager varsa onunla, yoksa systemd-networkd/ifupdown ile statik IP
if command -v nmcli >/dev/null && systemctl is-active -q NetworkManager; then
  nmcli -t -f NAME con show | grep -qx "makine-agi" || nmcli con add type ethernet ifname "$LAN_IF" con-name makine-agi
  nmcli con mod makine-agi ipv4.method manual ipv4.addresses "$LAN_IP" ipv4.gateway "" ipv4.never-default yes ipv6.method disabled
  nmcli con up makine-agi || true
else
  cat > /etc/network/interfaces.d/"$LAN_IF" <<NET
auto $LAN_IF
iface $LAN_IF inet static
    address $LAN_IP
NET
  ifdown "$LAN_IF" 2>/dev/null || true; ifup "$LAN_IF" || ip addr replace "$LAN_IP" dev "$LAN_IF"
fi

adim "IP yönlendirme"
cat > /etc/sysctl.d/90-iot2050-gw.conf <<SYS
net.ipv4.ip_forward=1
net.ipv6.conf.all.forwarding=0
SYS
sysctl --system >/dev/null

adim "Güvenlik duvarı (nftables)"
install -m 0755 "$BURASI/guvenlik-duvari.sh" /usr/local/sbin/iot2050-guvenlik-duvari
/usr/local/sbin/iot2050-guvenlik-duvari
cat > /etc/systemd/system/iot2050-fw.service <<'UNIT'
[Unit]
Description=IOT2050 saha guvenlik duvari
Before=network-pre.target netbird.service
Wants=network-pre.target
[Service]
Type=oneshot
ExecStart=/usr/local/sbin/iot2050-guvenlik-duvari
RemainAfterExit=yes
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable iot2050-fw.service

adim "NetBird (uzak erişim tüneli)"
command -v netbird >/dev/null || curl -fsSL https://pkgs.netbird.io/install.sh | sh
if [[ -n "${SETUP_KEY:-}" ]]; then
  netbird up --management-url "$NETBIRD_URL" --setup-key "$SETUP_KEY" --hostname "$CIHAZ_ADI"
  # Setup key tek seferlik kullanılır; dosyadan sil
  sed -i 's/^SETUP_KEY=.*/SETUP_KEY=/' "$CONF"
else
  echo "SETUP_KEY boş, NetBird kaydı atlandı (daha önce kaydedildiyse sorun yok)."
fi

adim "Yerel MQTT + merkeze köprü (internet kesilince veri tamponlanır)"
cat > /etc/mosquitto/conf.d/iot2050-gw.conf <<MQ
# Node-RED buraya yazar; sadece yerelden erişilebilir
listener 1883 127.0.0.1
allow_anonymous true
persistence true
max_queued_messages 200000
queue_qos0_messages false

connection merkez
address ${MERKEZ_NB_IP}:1883
remote_clientid ${SAHA_KODU}-kopru
remote_username ${SAHA_KODU}
remote_password ${MQTT_PAROLA}
cleansession false
restart_timeout 5 60
topic iot/${SAHA_KODU}/# out 1
MQ
chmod 0640 /etc/mosquitto/conf.d/iot2050-gw.conf
chgrp mosquitto /etc/mosquitto/conf.d/iot2050-gw.conf 2>/dev/null || true
systemctl enable mosquitto
systemctl restart mosquitto

adim "Dosya transferi (FileBrowser, sadece tünelden erişilir, port 8080)"
if ! command -v filebrowser >/dev/null; then
  curl -fsSL https://raw.githubusercontent.com/filebrowser/get/master/get.sh | bash
fi
install -d -m 0750 /srv/dosyalar /var/lib/filebrowser
cat > /etc/systemd/system/filebrowser.service <<'UNIT'
[Unit]
Description=FileBrowser (uzak dosya transferi)
After=network-online.target
[Service]
ExecStart=/usr/local/bin/filebrowser -r /srv/dosyalar -d /var/lib/filebrowser/filebrowser.db -a 0.0.0.0 -p 8080
Restart=on-failure
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
systemctl enable --now filebrowser

adim "Fabrika onay anahtarı"
install -m 0755 "$BURASI/onay-anahtari.sh" /usr/local/sbin/iot2050-onay-anahtari
cat > /etc/systemd/system/iot2050-onay.service <<'UNIT'
[Unit]
Description=IOT2050 uzak erisim onay anahtari
After=netbird.service
[Service]
ExecStart=/usr/local/sbin/iot2050-onay-anahtari
Restart=always
RestartSec=5
[Install]
WantedBy=multi-user.target
UNIT
systemctl daemon-reload
if [[ "$ONAY_ANAHTARI" == "evet" ]]; then
  systemctl enable --now iot2050-onay.service
else
  systemctl disable --now iot2050-onay.service 2>/dev/null || true
fi

adim "Durum"
netbird status 2>/dev/null | head -20 || true
echo
echo "Kurulum tamam."
echo "- NetBird panelinde bu cihazı (${CIHAZ_ADI}) 'Networks' altında routing peer yapın."
echo "  Kaynak (resource): ${SANAL_SUBNET:-$LAN_SUBNET}"
echo "- FileBrowser ilk parola: journalctl -u filebrowser | grep -i password"
[[ "$WAN_SSH" == "evet" ]] && echo "- UYARI: WAN üzerinden SSH açık. Testten sonra WAN_SSH=hayir yapıp 'sudo iot2050-guvenlik-duvari' çalıştırın."
exit 0
