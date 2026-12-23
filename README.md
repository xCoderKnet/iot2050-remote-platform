# IoT Uzak Servis Platformu (IOT2050)

Makine üreticileri (OEM) için uzak erişim, IoT veri toplama ve dosya transferi platformu. Her makineye bir SIMATIC IOT2050 takılır, tüm cihazlar merkez sunucuya bağlanır, yönetim tarayıcıdan yapılır.

Tasarım dokümanı: https://claude.ai/artifact/EgDEx4Yt5XEX3qWRBmAT7a

## Çözüm yapısı (Visual Studio 2026: `IotPlatform.slnx`)

| Proje | Nerede çalışır | Görevi |
|---|---|---|
| `src/IotPlatform.Web` | Merkez sunucu | Web paneli (Blazor) + API. Müşteri, saha, cihaz, makine, şablon, kullanıcı/rol yönetimi, "Bağlan" (NetBird), canlı veri, denetim kaydı |
| `src/IotPlatform.Agent` | IOT2050 | Kayıt, kalp atışı, ayar çekme, S7 PLC okuma, yerel tampon (SQLite), MQTT gönderimi, onay anahtarı |
| `src/IotPlatform.Contracts` | İkisi de | Agent ↔ platform sözleşmeleri |
| `tests/IotPlatform.Tests` | Geliştirici PC | Birim testleri + uçtan uca cihaz yaşam döngüsü testi |
| `deploy/` | | Sunucu ve IOT2050 kurulum dosyaları (`deploy/altyapi` = NetBird + MQTT + Guacamole altyapı paketi) |

## Hiyerarşi ve roller

Admin → Müşteri → Saha → Cihaz (IOT2050) → Makine (PLC). Bir cihaza birden çok makine bağlanabilir. Makineler "makine şablonu"ndan tag listesini alır.

| Rol | Kapsam |
|---|---|
| Süper Admin | Her şey |
| Servis Teknisyeni | Atandığı müşteriler: cihaz/makine yönetimi, uzak erişim |
| Müşteri Yöneticisi | Kendi firması: kullanıcılar, veri, uzak erişim |
| Müşteri Operatörü | Kendi firması: sadece veri |

## Bilgisayarda çalıştırma

1. `IotPlatform.slnx` dosyasını Visual Studio 2026 ile açın.
2. Başlangıç projesi: **IotPlatform.Web**. F5.
3. Geliştirme modunda SQLite veritabanı otomatik oluşur (`src/IotPlatform.Web/Data/iotplatform.db`).
4. Giriş: `admin@iot.local` / `Admin12345!` (sadece geliştirme ortamı, `appsettings.Development.json`).

Komut satırından: `dotnet run --project src/IotPlatform.Web` ve `dotnet test`.

> Projeler .NET 10 (LTS) hedefler. Bilgisayarda sadece .NET 11 SDK varsa da derlenir ve çalışır (`RollForward=Major`).

## Cihaz akışı

1. Panel → **Cihazlar** → "Yeni cihaz": cihaz stoğa eklenir, tek seferlik **kayıt anahtarı** gösterilir.
2. Agent'ı derleyin: `dotnet publish src/IotPlatform.Agent -c Release -r linux-arm64 -o publish/agent` (tek dosya, IOT2050'de .NET gerekmez).
3. `publish/agent/iot-agent`, `deploy/agent/kur.sh` ve `deploy/agent/iot-agent.service` dosyalarını IOT2050'ye kopyalayıp: `sudo ./kur.sh https://panel.ornek.com <kayıt-anahtarı>`
4. Agent kaydolur, NetBird tüneline katılır, panelde "Çevrimiçi" görünür.
5. Panelde cihazı müşteri/sahaya atayın, makine ekleyin (PLC IP, rack/slot, şablon). Agent yeni ayarı kendisi çeker ve veri gelmeye başlar.

Agent'ı PC'de denemek için: `src/IotPlatform.Agent/appsettings.Development.json` içinde `PlatformUrl` ve `EnrollmentToken` verip `dotnet run --project src/IotPlatform.Agent` (S7 PLC'ye ağdan erişim gerekir).

## Sunucu kurulumu (üretim)

1. `deploy/altyapi/server/01-netbird-kur.sh` ile NetBird (tünel + Traefik + Let's Encrypt).
2. NetBird panelinde bir servis kullanıcısı ve Personal Access Token oluşturun, cihaz grubu açın.
3. `deploy/platform/.env.example` → `.env`, değerleri doldurun, `docker compose up -d --build`.
4. EMQX panelinde (`127.0.0.1:18083`, SSH tüneli ile) Authentication ve Authorization için HTTP sunucusu olarak `http://platform:8080/api/mqtt/auth` ve `/api/mqtt/acl` tanımlayın, `X-Emqx-Secret` başlığını ekleyin.

Üretimde veritabanı PostgreSQL'dir ve şema migration ile güncellenir (`src/IotPlatform.Web/Data/Migrations`). Yeni migration (Identity ayarları Program.cs'ten gelsin diye uygulama üzerinden, PostgreSQL sağlayıcısıyla): `Database__Provider=Postgres ConnectionStrings__DefaultConnection="Host=localhost;Database=x;Username=x;Password=x" dotnet ef migrations add <Ad> -p src/IotPlatform.Web -o Data/Migrations`. Ardından `dotnet ef migrations has-pending-model-changes` boş dönmeli.

## OPC UA makineler (ör. SINUMERIK ONE)

Panelde şablonu **OPC UA** protokolüyle açın; tag adresi NodeId'dir (ör. `ns=2;s=/Channel/Parameter/R[u1,10]`). Kullanıcı adı ve parola panele yazılmaz, sadece cihazda `/etc/iot-agent/appsettings.json` içinde durur:

```json
{ "Agent": { "OpcUa": { "<makine kimliği>": { "Username": "iot", "Password": "..." } } } }
```

Agent şifreli bağlantı ister ve sunucu sertifikasını ilk bağlantıda kaydeder; sertifika değişirse bağlanmaz. Agent'ın kendi sertifikası (`/var/lib/iot-agent/opcua/pki/own/certs`) makinede güvenilir olarak onaylanmalıdır.

## İş emri ve dosya gönderme

Panelde cihaz sayfası → makine → **İş emirleri**. Cihaz emri sunucudan kendisi çeker (`/api/agent/orders`), dosyanın SHA-256 özetini doğrular, makineye yazar ve cevabı bildirir. Emir makineyi başlatmaz. **Sanal** makineler her zaman emir alır. Gerçek S7 makineye yazma varsayılan olarak kapalıdır ve sadece cihazda, `/etc/iot-agent/appsettings.json` içinde açılır:

```json
{ "Agent": { "OrderWriteMachines": [ "<makine kimliği>" ] } }
```

S7'de yalnızca DB101 (IoT_Emir) yazılır, cevap DB102'den (IoT_Durum) okunur; alanlar `S7OrderTarget.cs` içindedir. OPC UA makineye emir yazma henüz yok.

## Canlı 3D makine görünümü

Makine şablonunda **3D model** seçilirse cihaz sayfasında canlı değerlerin yanında makinenin 3D modeli çalışır (ilk model: boru lazer). Yalnızca gösterir, makineye yazmaz. Tag'ler ada göre bulunur (`X_Pos`, `A_Pos`, `R90`…; baştaki sıra numarası ve sondaki açıklama önemsizdir), eksik olanlar şablon sayfasında yazar.

- Akış: telemetri → `LiveTelemetry` (bellek) → tarayıcı. Geçmiş kaydından bağımsızdır; `HistoryIntervalSeconds` sınırı aynen geçerlidir.
- Görüntü 1-3 sn geriden oynatılır, iki okumanın arası doldurulur. Veri kesilirse, geçersizse ya da `ReadCount` durursa 3D grileşir ve nedeni yazar.
- Model dosyası (`Models3D/*.glb`) `/api/3d/{makine}` üzerinden yalnızca o makineyi görebilen kullanıcıya verilir.
- Yeni model: `Models3D/<ad>.glb`, `wwwroot/js/<ad>.js`, `MachineModels` listesi ve `Machine3DView.razor.js` içindeki `MODELS`.

## Uzak erişim ("Bağlan")

Teknisyen panelde makineyi seçip **Bağlan** der. Platform yetkiyi ve makinedeki onay anahtarını kontrol eder, NetBird API ile **sadece o kullanıcıya, sadece o makinenin portlarına, süreli** bir erişim kuralı açar. Teknisyen PC'sindeki NetBird istemcisiyle TIA Portal'dan PLC'ye IP ile bağlanır. Süre dolunca kural silinir, her şey denetim kaydına yazılır.

NetBird ayarlanmamışsa (`NetBird:ManagementUrl` boş) Bağlan "simülasyon" modunda çalışır: oturum ve denetim kaydı oluşur, tünel kuralı açılmaz.

## Yol haritası

- [x] Faz 1 iskeleti: roller, çok kiracılı kapsam, cihaz kaydı, kalp atışı, ayar dağıtımı, S7 okuma, tampon + MQTT, canlı değerler, Bağlan, denetim kaydı
- [ ] Grafikler (TagSample geçmişi), alarmlar (e-posta/Telegram)
- [ ] Panelden dosya transferi, tarayıcıdan HMI/VNC (Guacamole)
- [ ] Modbus TCP ve OPC UA okuyucular, müşteriye yerel OPC UA yayını
- [ ] Agent uzaktan güncelleme (OTA)
