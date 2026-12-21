# IOT2050 Uzak Erişim Platformu (Secomea benzeri)

SIMATIC IOT2050 (6ES7647-0BB00-1YA2) + kendi sunucunuz ile uzak erişim, IoT veri toplama ve dosya transferi.

| Secomea | Bu paket |
|---|---|
| GateManager | VPS üzerinde NetBird yönetim sunucusu (`server/01`) |
| SiteManager | IOT2050 + `iot2050/kurulum.sh` |
| LinkManager | Teknisyen PC'sinde NetBird istemcisi |
| LinkManager Mobile | Guacamole, `https://erisim.<alan-adınız>` |
| Data Collection | Node-RED → yerel Mosquitto → köprü → merkez MQTT → InfluxDB → Grafana |
| Secure File Transfer | IOT2050 üzerinde FileBrowser + SFTP (tünelden), merkezde FileBrowser |

```
 Teknisyen PC (NetBird) ──┐
 Tarayıcı (Guacamole) ────┤ 443 / WireGuard
                          ▼
                 ┌──────────────────┐
                 │ VPS (merkez)     │  NetBird + Traefik, Guacamole,
                 │                  │  Mosquitto, InfluxDB, Grafana, FileBrowser
                 └────────▲─────────┘
                          │ sadece giden bağlantı (fabrikada port açılmaz)
                 ┌────────┴─────────┐
   WAN (eno1) ── │ IOT2050          │ ── LAN (eno2) ── PLC / HMI / sürücüler
                 └──────────────────┘
```

---

## 0. Gerekenler

- Ubuntu 22.04/24.04 bir VPS (2 vCPU, 4 GB RAM, 40+ GB disk), açık portlar: **80/tcp, 443/tcp, 3478/udp**
- Bir alan adı. DNS'te VPS IP'sine yönlenen A kayıtları:
  `nb.<alan>`, `erisim.<alan>`, `grafana.<alan>`, `dosya.<alan>`
- IOT2050'de Siemens **Example Image** veya **Industrial OS** (SD kart / eMMC), internete çıkabilen WAN portu

## 1. Merkez sunucu

```bash
# Dosyaları VPS'e kopyalayın, sonra:
cd server
sudo NETBIRD_DOMAIN=nb.ornek.com NETBIRD_LETSENCRYPT_EMAIL=sen@ornek.com ./01-netbird-kur.sh
```

`https://nb.ornek.com` adresinden yönetici hesabını oluşturun. Panelde:

1. **Gruplar:** `sahalar`, `teknisyenler`, `merkez-sunucu`
2. **Setup Keys:** `merkez-sunucu` grubu için bir anahtar, her saha için (tek kullanımlık) `sahalar` grubunda bir anahtar
3. **Access Control → Policies:** varsayılan "All → All" politikasını **silin**, yerine:
   - `teknisyenler` → `sahalar` (TCP 22, 1880, 8080) : IOT2050'nin kendisine SSH/SFTP, Node-RED ve FileBrowser
   - `merkez-sunucu` ↔ `sahalar` (TCP 1883) : MQTT köprüsü
   - Makine ağı erişimi 4. adımdaki Networks kaynakları üzerinden verilir

```bash
sudo NETBIRD_DOMAIN=nb.ornek.com SETUP_KEY=<merkez-key> ./02-netbird-istemci.sh   # çıktıdaki NetBird IP'yi not alın
sudo ./03-stack-kur.sh      # ilk çalıştırmada .env oluşturur: BASE_DOMAIN'i düzeltip tekrar çalıştırın
sudo ./04-guvenlik-duvari.sh
sudo ./saha-ekle.sh saha01  # MQTT kullanıcı/parola verir
```

İlk girişler: Guacamole `guacadmin/guacadmin` (**hemen değiştirin**, TOTP ilk girişte kurulur), Grafana `admin` + `.env` parolası, FileBrowser parolası `docker logs filebrowser` içinde.

## 2. IOT2050

```bash
# Klasörü IOT2050'ye kopyalayın (scp -r iot2050 root@<ip>:/root/)
cd iot2050
cp iot2050.conf.example iot2050.conf
nano iot2050.conf    # WAN/LAN portları, LAN_IP, NETBIRD_URL, SETUP_KEY, SAHA_KODU, MQTT_PAROLA, MERKEZ_NB_IP
sudo ./kurulum.sh
```

Kurulum şunları yapar: makine ağı portuna statik IP, IP yönlendirme, nftables güvenlik duvarı, NetBird kaydı, yerel Mosquitto + merkeze köprü (internet kesilince veriyi diskte tamponlar), FileBrowser (port 8080, sadece tünelden), isteğe bağlı onay anahtarı servisi.

> **Dikkat:** güvenlik duvarı WAN'dan gelen her şeyi kapatır. `WAN_SSH=evet` devreye alma içindir; test bitince `hayir` yapıp `sudo iot2050-guvenlik-duvari` çalıştırın. Makine ağı portundan SSH her zaman açıktır.

## 3. Makine ağını yayınlama (NetBird → Networks)

1. **Networks → Add Network:** ör. `saha01-makine`
2. **Add Resource:** `192.168.0.0/24` (veya `SANAL_SUBNET` kullandıysanız `10.101.0.0/24`), erişim: `teknisyenler` ve `merkez-sunucu` grupları
3. **Add Routing Peer:** `saha01-iot2050`, **Masquerade açık** (PLC'lerde ağ geçidi ayarı gerekmez)

### Çakışan ağlar
Her makine üreticisi 192.168.0.x kullanıyorsa her sahaya `SANAL_SUBNET` verin (10.101.0.0/24, 10.102.0.0/24...). IOT2050 1:1 çevirir: `10.101.0.10 → 192.168.0.10`. Bu mod NetBird'ün kendi yönlendirme kurallarıyla birlikte ilk sahada mutlaka test edilmeli.

## 4. Kullanım

**TIA Portal / STEP 7 (LinkManager yerine):** Teknisyen PC'sine NetBird istemcisini kurun (`teknisyenler` grubu), `netbird up --management-url https://nb.ornek.com`, tarayıcıdan giriş. Sonra TIA Portal'da PLC'ye **IP adresiyle** bağlanın (Online → Go online, Accessible devices'ta IP girerek). PROFINET DCP taraması (cihaz bulma, isim atama) katman 2 olduğu için tünelden çalışmaz.

**Tarayıcıdan (Guacamole):** `https://erisim.<alan>` → Settings → Connections: VNC (HMI/Panel PC), RDP (Windows PC), SSH veya Telnet. Bağlantıda "Recording path" = `${HISTORY_PATH}/${HISTORY_UUID}` yazarsanız oturum videoya kaydedilir ve geçmişten izlenir.

**Veri toplama:** IOT2050'de Node-RED'e (`http://<iot2050-netbird-ip>:1880`) `node-red-contrib-s7` kurun, `iot2050/node-red/s7-mqtt-ornek.json` akışını içe aktarın, PLC IP'sini ve DB adreslerini düzenleyin. S7-1200/1500'de: veri bloğu "Optimized block access" kapalı, CPU'da "PUT/GET izin ver" açık olmalı. Mesajlar `iot/<saha>/<cihaz>` konusuna JSON olarak gider, Grafana'da `makine` ölçümü altında `saha` ve `cihaz` etiketleriyle görünür.

**Dosya transferi:**
- WinSCP/FileZilla ile SFTP: `<iot2050-netbird-ip>:22`
- Tarayıcıdan: `http://<iot2050-netbird-ip>:8080` (ilk parola: `journalctl -u filebrowser`)
- Merkez arşiv: `https://dosya.<alan>`

**Onay anahtarı:** IOT2050'nin bir dijital girişine anahtar bağlayın, `gpioinfo` ile çip/hat numarasını bulun, `ONAY_ANAHTARI=evet` yapıp kurulumu tekrar çalıştırın. Anahtar kapalıyken tünel kapanır, olaylar `journalctl -t iot2050-onay` içinde.

## 5. Güvenlik kontrol listesi

- [ ] NetBird'de "All → All" politikası silindi
- [ ] Kullanıcı girişleri SSO/2FA ile (NetBird panel → Settings → Identity Providers)
- [ ] Guacamole `guacadmin` parolası değişti, TOTP aktif
- [ ] IOT2050'de `WAN_SSH=hayir`, root parolası değişti, SSH anahtarla
- [ ] VPS'te 1883 sadece wt0 (`04-guvenlik-duvari.sh`)
- [ ] Setup key'ler tek kullanımlık ve süreli

## 6. Sorun giderme

| Belirti | Kontrol |
|---|---|
| IOT2050 panelde görünmüyor | `netbird status -d`, WAN'dan 443'e çıkış var mı |
| PLC'ye ping yok | Networks'te routing peer + masquerade, `nft list ruleset`, PLC IP'si LAN_SUBNET içinde mi |
| Grafana'da veri yok | IOT2050: `mosquitto_sub -t 'iot/#' -v`; VPS: `docker logs telegraf` |
| Köprü bağlanmıyor | `journalctl -u mosquitto`, MERKEZ_NB_IP doğru mu, merkez↔sahalar 1883 politikası var mı |
