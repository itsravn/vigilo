<img src="docs/logo.png" width="96" alt="Vigilo logosu">

# Vigilo

Windows sistem tepsisinde çalışan, oyunda fark edilmeyecek kadar hafif sistem sağlığı monitörü.
Ayrıntılı plan: [docs/PLAN.md](docs/PLAN.md).

## Kurulum

1. [Releases](../../releases) sayfasından `Vigilo-<sürüm>-kurulum.exe` dosyasını indirip çalıştırın. Yönetici izni ister;
   .NET kurulu olması gerekmez (paket kendi çalışma zamanını taşır).
2. "Windows açılınca Vigilo'yu başlat" seçili kalırsa Vigilo oturum açılışında tam sensör erişimiyle başlar.
3. CPU sıcaklığı için [PawnIO](https://pawnio.eu/) kurun. PawnIO yoksa Vigilo sınırlı modda çalışır: GPU, yük,
   bellek, disk sağlığı ve ağ okunur, CPU sıcaklığı okunmaz.

Kaldırma: Ayarlar > Uygulamalar > Vigilo. Açılış görevi silinir; kayıtlı geçmişin (`%LOCALAPPDATA%\Vigilo`) silinmesi sorulur.
Kurulum istemeyenler için `Vigilo-<sürüm>-tasinabilir.zip` de var; bu sürümde "Windows ile başlat" çalışmaz
(güvenlik gereği yalnızca Program Files altındaki kopya için kurulur).

Vigilo ağa çıkmaz, telemetri göndermez. Tüm veri bilgisayarınızda, `%LOCALAPPDATA%\Vigilo` altında kalır.

## Özellikler

- **Tepsi simgesi:** seçilen değer (GPU/CPU sıcaklığı veya yükü) simgenin üstünde yazar.
- **Açılır panel:** 6 kart, son 10 dakikanın mini grafikleri.
- **Geçmiş:** 24 saat, 7 gün ve 30 gün grafikleri, oyun oturumları ve sağlık olayları.
- **Oyun oturumları:** tam ekran ya da yoğun GPU kullanımıyla kendiliğinden algılanır. Her oturum için ortalama ve en yüksek sıcaklık, yük ve yavaşlama sayısı tutulur.
- **Sağlık uyarıları:**
  - bellek baskısı
  - boşta anormal yük
  - sıcaklığın haftalar içinde artması
  - GPU'nun yavaşlaması (throttling)
  - NVMe disk ömrü, yedek alanı ve sıcaklığı
- **Ayarlar** (paneldeki dişli simgesi): bildirimleri aç/kapat, sessiz saatler, oyunda erteleme, bilgi düzeyindeki olaylar, tepsi simgesi değeri, veri klasörü.
- **Bütçe** (panel kapalıyken): CPU %0,3'ün, bellek 60 MB'ın, disk yazma 2 MB/saat'in altında.

## Sürüm çıkarma

`Directory.Build.props` içindeki sürümü güncelleyip `v1.2.3` biçiminde bir etiket itin. Release iş akışı testleri çalıştırır,
kurulum paketini derler ve taslak bir GitHub Release açar. Yerelde: `pwsh installer/build.ps1` (Inno Setup 6 gerekir).

## Geliştirme gereksinimleri

- Windows 10/11 x64, [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- Tam sensör erişimi için [PawnIO](https://pawnio.eu/) ve yönetici yetkisi. Bunlar yoksa Vigilo sınırlı modda çalışır
  (CPU sıcaklığı okunamaz, GPU ve yük değerleri okunur). WinRing0 hiçbir zaman kullanılmaz.

## Komutlar

```powershell
dotnet build -c Release
dotnet test

# Sensör dökümü (tam erişim için yönetici PowerShell'den çalıştırın)
dotnet run --project src/Vigilo.App -- --dump
dotnet run --project src/Vigilo.App -- --dump --out dump.txt   # dosyaya da yaz
dotnet run --project src/Vigilo.App -- --dump --storage        # diskleri de aç (yavaş kademe)

# Tepsi uygulaması (varsayılan). Tam erişim için yönetici olarak çalıştırın.
dotnet run --project src/Vigilo.App -c Release

# Öz test: ~13 dk ölçüm (CPU/RAM/disk bütçesi, panel açılış süresi, sensörler, 24 saat kayıt), rapor panoya kopyalanır.
# Tepsi menüsünden "Kendini test et" ile de başlar. Dakika verilebilir: --selftest 60 (disk için daha kesin).
dotnet run --project src/Vigilo.App -c Release -- --selftest

# Yalnızca toplayıcı + kayıt, konsolda (Ctrl+C ile durur). Veritabanı: %LOCALAPPDATA%\Vigilo\vigilo.db
dotnet run --project src/Vigilo.App -c Release -- --collect

# Performans ölçümü (Vigilo çalışırken)
dotnet run --project tools/PerfProbe -- --minutes 5
```

## Yapı

```
Vigilo.sln
  src/Vigilo.Core/      sensör soyutlaması, modeller, HealthEngine
  src/Vigilo.Storage/   SQLite, BatchWriter, rollup
  src/Vigilo.App/       WPF, tepsi, panel, ayarlar
  tests/Vigilo.Tests/   xUnit, sahte sensör kaynağı
  tools/PerfProbe/      kendi CPU/RAM tüketimini ölçen araç
```
