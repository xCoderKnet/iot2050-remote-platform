#!/usr/bin/env bash
# VPS: NetBird yönetim sunucusunu (GateManager karşılığı) resmi betikle kurar.
# Kullanım: sudo NETBIRD_DOMAIN=nb.ornek.com NETBIRD_LETSENCRYPT_EMAIL=sen@ornek.com ./01-netbird-kur.sh
set -euo pipefail

: "${NETBIRD_DOMAIN:?NETBIRD_DOMAIN gerekli (ör. nb.ornek.com)}"
: "${NETBIRD_LETSENCRYPT_EMAIL:?NETBIRD_LETSENCRYPT_EMAIL gerekli}"
KURULUM_DIZINI="${KURULUM_DIZINI:-/opt/netbird}"

if ! command -v docker >/dev/null 2>&1; then
  echo ">> Docker kuruluyor"
  curl -fsSL https://get.docker.com | sh
fi
for p in curl jq; do command -v "$p" >/dev/null || apt-get install -y "$p"; done

mkdir -p "$KURULUM_DIZINI"
cd "$KURULUM_DIZINI"
# Proje adı 'netbird' sabit: Traefik ağı 'netbird_netbird' olur, ek servisler bu ağa bağlanır.
export COMPOSE_PROJECT_NAME=netbird
export NETBIRD_DOMAIN NETBIRD_LETSENCRYPT_EMAIL
# 0 = yerleşik Traefik (80/443 ve Let's Encrypt'i o yönetir)
export NETBIRD_REVERSE_PROXY_TYPE="${NETBIRD_REVERSE_PROXY_TYPE:-0}"

curl -fsSL https://github.com/netbirdio/netbird/releases/latest/download/getting-started.sh -o getting-started.sh \
  || curl -fsSL https://raw.githubusercontent.com/netbirdio/netbird/main/infrastructure_files/getting-started.sh -o getting-started.sh
bash getting-started.sh

echo
echo "Tamam. Panel: https://${NETBIRD_DOMAIN}"
echo "Açık olması gereken portlar: 80/tcp, 443/tcp, 3478/udp"
