#!/usr/bin/env bash
# IOT2050 saha güvenlik duvarı.
#  - WAN'dan makine ağına HİÇBİR şey geçmez.
#  - Makine ağına sadece NetBird tünelinden (wt0) erişilir. Kim neye erişir: NetBird politikaları.
#  - IOT2050'nin kendisine SSH/FileBrowser sadece tünelden (ve makine ağından SSH).
set -euo pipefail
# shellcheck disable=SC1091
source /etc/iot2050-gw/iot2050.conf

WAN_SSH_KURALI=""
[[ "${WAN_SSH:-hayir}" == "evet" ]] && WAN_SSH_KURALI="iifname \"$WAN_IF\" tcp dport 22 accept"

nft delete table inet iot2050_gw 2>/dev/null || true
nft delete table ip iot2050_nat 2>/dev/null || true

nft -f - <<NFT
table inet iot2050_gw {
  chain input {
    type filter hook input priority 0; policy drop;
    iif "lo" accept
    ct state established,related accept
    ct state invalid drop
    meta l4proto { icmp, ipv6-icmp } accept
    # DHCP istemcisi (WAN)
    iifname "$WAN_IF" udp sport 67 udp dport 68 accept
    # WireGuard eşler arası bağlantı (kimlik doğrulamalı, güvenli)
    iifname "$WAN_IF" udp dport 51820 accept
    # Tünelden: SSH/SFTP, Node-RED, FileBrowser, NetBird DNS
    iifname "wt0" tcp dport { 22, 1880, 8080 } accept
    iifname "wt0" meta l4proto { tcp, udp } th dport 53 accept
    # Makine ağından yerel bakım için SSH
    iifname "$LAN_IF" tcp dport 22 accept
    $WAN_SSH_KURALI
  }
  chain forward {
    type filter hook forward priority 0; policy drop;
    ct state established,related accept
    iifname "wt0" oifname "$LAN_IF" accept
  }
}
NFT

if [[ -n "${SANAL_SUBNET:-}" ]]; then
  # 1:1 NAT: tünelden gelen SANAL_SUBNET adresleri gerçek makine ağına çevrilir
  # ör. 10.101.0.10 -> 192.168.0.10
  nft -f - <<NFT
table ip iot2050_nat {
  chain prerouting {
    type nat hook prerouting priority dstnat; policy accept;
    iifname "wt0" ip daddr $SANAL_SUBNET dnat ip prefix to ip daddr map { $SANAL_SUBNET : $LAN_SUBNET }
  }
}
NFT
fi
echo "Güvenlik duvarı yüklendi."
