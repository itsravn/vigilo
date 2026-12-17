# Vigilo – Geliştirme Planı

2026-12-14 · bora

## Özet ve hedefler

Hedef, Windows sistem tepsisinde yaşayan, oyun sırasında fark edilmeyecek kadar hafif çalışan ve donanım verisini geçmişe dönük kaydeden bir sistem sağlığı monitörü. Uygulamanın adı: **Vigilo**. Teknoloji: C# / .NET 10, sensör tarafında LibreHardwareMonitorLib, kayıt için SQLite.

- **Hafiflik:** Arka planda ortalama %0,3 CPU'nun ve 60 MB RAM'in altında kalmalı. Oyunda ölçülebilir FPS kaybı olmamalı.
- **Erişim:** Tepsi simgesine tıklayınca saatin üstünde açılan küçük bir panel. Ayrı bir ana pencere olmayacak.
- **Sağlık:** Anlık değerlerin yanında uzun vadeli eğilimler ve uyarılar: sıcaklık kayması, throttling, disk aşınması, RAM baskısı.
- **Gizlilik:** Tamamen yerel çalışır. Telemetri ve internet bağlantısı yok.
- **Kapsam dışı:** Fan kontrolü, overclock, RGB ve oyun içi overlay. Bunlar hem riskli hem de ağır.

## Alternatifler

Piyasada canlı değer gösteren çok araç var. Ama hafif bir tepsi arayüzünü, uzun vadeli kaydı ve sağlık yorumunu bir arada sunan ücretsiz bir araç yok. Vigilo'nun konumu bu boşluk.

| Araç | Tür / lisans | Güçlü yanı | Eksiği (bizim için) |
| --- | --- | --- | --- |
| [HWiNFO](https://www.ghacks.net/2018/12/20/hwinfo-6-0-released-with-monitoring-optimizations/) | Kapalı kaynak, kişisel kullanımda ücretsiz | En doğru ve en geniş sensör kapsamı, CSV/JSON log | Ücretsiz sürümde paylaşımlı bellek 12 saat sonra kapanıyor, otomatik loglama Pro'da. Tepsi paneli yok, sağlık yorumu yapmıyor |
| [LibreHardwareMonitor](https://github.com/LibreHardwareMonitor/LibreHardwareMonitor) | Açık kaynak (MPL-2.0), C# | NuGet kütüphanesi, NVIDIA/AMD/Intel GPU desteği | Arayüzü bir ağaç görünümü. Geçmiş kaydı ve sağlık analizi yok |
| [TrafficMonitor](https://github.com/zhongyang219/TrafficMonitor) | Açık kaynak, C++ | Görev çubuğuna gömülü, eklenti sistemi, tema desteği | Odağı ağ trafiği. Sıcaklık için ayrı eklenti gerekiyor, sağlık geçmişi yok |
| [TrayTemps](https://alternativeto.net/software/traytemps/about/) | Açık kaynak (MIT) | Tepsi simgesinde CPU/GPU sıcaklığı, alarmlar | Sadece sıcaklık ve yük. Uzun vadeli kayıt yok |
| [Tray Monitor](https://sourceforge.net/projects/tray-monitor.mirror/) | Açık kaynak (MIT), C# | Tepsi göstergeleri, pil bilgisi | Basit kullanım yüzdeleri, sağlık verisi yok |
| [Sidebar Diagnostics](https://www.ghacks.net/2019/08/26/sidebar-diagnostics-is-an-open-source-hardware-monitor-program/) | Açık kaynak, .NET | Masaüstü kenar çubuğu, LHM tabanlı | Ekranda sürekli yer kaplıyor, geçmiş kaydı yok |
| [LiteMonitor](https://sourceforge.net/mirror/litemonitor/) | Açık kaynak, LHM tabanlı | Görev çubuğu HUD, FPS ve VRAM | Gösterim odaklı, analiz yok |
| MSI Afterburner + RTSS | Ücretsiz, kapalı kaynak | Oyun içi overlay, grafikler | Oyuna enjekte oluyor, ağır. Sağlık geçmişi yok |

**Farklılaşma noktaları:** (1) Mutlak sıcaklık yerine, aynı yükteki sıcaklık değerini haftalar boyunca karşılaştırıp kaymayı yakalamak. (2) Bir oyun oturumu bitince "oturum özeti" çıkarmak. (3) SMART ve SSD aşınma takibi. (4) Kendi kaynak tüketimini panelde göstermek.

## GitHub incelemesi: çıkarılan dersler

En kritik ders sürücü tarafında: eski WinRing0 sürücüsünü kullanan araçları Microsoft Defender karantinaya alıyor. Bu yüzden Vigilo, PawnIO kullanan güncel LibreHardwareMonitorLib ile başlamalı.

- **Sürücü güvenliği.** Microsoft, WinRing0'ı [CVE-2020-14979 kapsamında bilinen bir açık olarak sınıflandırıyor](https://support.microsoft.com/windows/security/threat-malware-protection/microsoft-defender-antivirus-alert-vulnerabledriver-winnt-winring0). Fan Control gibi projeler [LHM'nin PawnIO sürümüne geçti](https://malwaretips.com/threads/windows-11-10-is-flagging-winring0-on-your-pc-monitoring-fan-control-apps-heres-why.135137/post-1119827). PawnIO, düşük seviyeli erişimi doğrudan açmak yerine [imzalı modüller üzerinden](https://gitlab.com/CalcProgrammer1/OpenRGB/-/merge_requests/2833) sunuyor. Biz de WinRing0'ı hiç paketlemeyeceğiz.
- **LibreHardwareMonitorLib aktif geliştiriliyor.** Kararlı sürüm 0.9.6 (Şubat 2026). [NuGet'te Kasım 2026'ya kadar 0.9.7 ön sürümleri çıkmaya devam ediyor](https://www.nuget.org/packages/LibreHardwareMonitorLib). Kütüphane .NET 8, 9 ve 10'u destekliyor. Bu yüzden sürümü sabitleyeceğiz ve yalnızca bilinçli olarak yükselteceğiz.
- **Tepsi bileşeni.** [H.NotifyIcon](https://www.Github.com/HavenDV/H.NotifyIcon) WPF ve WinUI için bakımı süren bir tepsi kütüphanesi. Dinamik ikon üretimi (simgenin üstüne sıcaklık yazmak) ve Efficiency Mode desteği var. Bu ikisi tam ihtiyacımız olan şey.
- **Görev çubuğuna gömülme kırılgan.** TrafficMonitor'ün wiki'si, pencereyi [görev çubuğunun alt penceresi olarak gömmenin bazı durumlarda başarısız olduğunu](https://github.com/zhongyang219/TrafficMonitor/wiki/Taskbar-Window) belirtiyor. Biz gömme yerine standart tepsi simgesi + açılır panel kullanacağız.
- **Eklenti mimarisi işe yarıyor.** TrafficMonitor, sıcaklık izlemeyi [ana uygulamadan bir donanım eklentisine taşıdı](https://gitee.com/Guard_Byte/TrafficMonitor). Biz de sensör kaynaklarını bir arayüzün arkasına koyacağız: `ISensorSource` (LHM, NVML, Windows PDH).
- **HWiNFO ile birlikte yaşama.** HWiNFO'nun [Pro sürümü otomatik loglama ekliyor ve ücretsiz sürümdeki 12 saatlik paylaşımlı bellek sınırını kaldırıyor](https://www.ghacks.net/2018/12/20/hwinfo-6-0-released-with-monitoring-optimizations/). Bu yüzden HWiNFO'yu birincil kaynak yapmayacağız. v2'de isteğe bağlı bir kaynak olarak eklenebilir.
- **Yeniden kullanılacak referans projeler:** [OhmGraphite](https://newreleases.io/project/github/nickbabcock/OhmGraphite/release/v0.37.0) (LHM verisini Windows servisi olarak dışarı aktarıyor, toplayıcı döngüsü için iyi bir örnek). LiteMonitor ve TrayTemps tepsi ve HUD arayüz fikirleri için incelenebilir.

## Mimari ve teknoloji seçimi

Tek bir süreç çalışacak. Bu süreç arka planda veri toplar ve tepsi simgesini yönetir. Panel penceresi yalnızca açıldığında oluşturulur, kapanınca tamamen yok edilir.

| Katman | Seçim | Neden |
| --- | --- | --- |
| Çalışma zamanı | .NET 10 (LTS), x64 | LHM .NET 10'u destekliyor, uzun destek süresi var |
| Sensörler | LibreHardwareMonitorLib (PawnIO) + Windows PDH sayaçları | Tüm GPU markaları ve sıcaklıklar LHM'den, CPU/disk/ağ yüzdeleri PDH'den ucuza okunur |
| Tepsi | H.NotifyIcon.Wpf | Dinamik ikon, Efficiency Mode, bakımı sürüyor |
| Panel arayüzü | WPF + küçük, el yapımı grafik kontrolü | Ağır grafik kütüphanesi yok. Grafik `StreamGeometry` ile çizilir |
| Kayıt | SQLite (Microsoft.Data.Sqlite), WAL modu | Tek dosya, sunucu gerekmez, sorgulaması kolay |
| Başlatma | Görev Zamanlayıcı: oturum açılışında, en yüksek yetkiyle | PawnIO için yönetici gerekiyor ama her açılışta UAC penceresi çıkmaz |
| Dağıtım | Tek dosya, self-contained, ReadyToRun | Hızlı açılış, kullanıcıda .NET kurulu olması gerekmez |

**Süreç içi bileşenler**

1. `SamplerService`: Zamanlayıcıyla çalışan toplayıcı. Üç kademe: hızlı (2 sn: yük, sıcaklık, saat, güç), orta (30 sn: en çok kaynak kullanan 5 işlem), yavaş (1 saat: SMART, SSD aşınması).
2. `ISensorSource`: Kaynak soyutlaması. `LhmSource`, `PdhSource`, ileride `NvmlSource` ve `HwInfoSource`.
3. `RingBuffer`: Son 10 dakikayı bellekte tutar. Panel ilk açıldığında grafikleri buradan anında çizer.
4. `BatchWriter`: 60 saniyede bir tek transaction ile SQLite'a yazar.
5. `Rollup + Retention`: Saatlik görevler. Ham veri 7 gün, dakikalık ortalama 90 gün, saatlik ortalama süresiz tutulur.
6. `HealthEngine`: Yük kovasına göre taban çizgisi çıkarır, kaymaları ve olayları üretir.
7. `TrayController` + `FlyoutWindow`: Simge, sağ tık menüsü, tıklamayla açılan panel.
8. `GameSessionDetector`: Tam ekran veya yüksek GPU yükü algılanınca oturum başlatır, bitince özet çıkarır.

**Veritabanı şeması (özet)**

```
sensors(id, key, hw_type, hw_name, sensor_type, name, unit)  -- yalnızca diske kaydedilen sensörler
layouts(id, sensor_ids BLOB)                                   -- ham satırın sütun düzeni
samples_raw(ts INTEGER PK, layout_id, data BLOB)               -- 7 gün; tik başına tek satır, float32 dizisi
samples_min(sensor_id, hour_ts, data BLOB)                     -- 90 gün; sensör-saat başına 60 × (avg, min, max)
samples_hour(ts, sensor_id, avg, min, max)                     -- süresiz
events(ts, kind, severity, sensor_id, message)                 -- uyarılar
sessions(id, start_ts, end_ts, process_name, summary_json)     -- oyun oturumları
```

> Faz 2 notu: İlk tasarım (sensör başına satır, `(sensor_id, ts)` anahtarı) 60 sensörde saatte ~44 MB disk yazmasına
> yol açıyordu (WAL + checkpoint). Ham veri tik başına tek satıra, dakikalık özet sensör-saat başına tek satıra
> paketlendi; 60 sensörde ölçülen yazma ~1,8 MB/saat. Çekirdek başına sensörler ve voltajlar diske yazılmaz,
> yalnızca bellekteki RingBuffer'da durur.

**Proje yapısı**

```
Vigilo.sln
  src/Vigilo.Core/      sensör soyutlaması, modeller, HealthEngine
  src/Vigilo.Storage/   SQLite, BatchWriter, rollup
  src/Vigilo.App/       WPF, tepsi, panel, ayarlar
  tests/Vigilo.Tests/   xUnit, sahte sensör kaynağı
  tools/PerfProbe/         kendi CPU/RAM tüketimini ölçen araç
```

## Özellik listesi

MVP'nin amacı tek bir şeyi kanıtlamak: tepside canlı değer gösterip veriyi kaydederken oyunda hiç iz bırakmamak. Sağlık analizi v1'de, ekstralar v2'de geliyor.

**MVP**

- Tepsi simgesi. Simgenin üstünde seçilebilir canlı bir değer gösterilir (varsayılan: GPU sıcaklığı). Renk eşiklere göre değişir.
- Tıklayınca açılan panel: CPU, GPU, VRAM, RAM, disk ve ağ kartları. Her kartta anlık değer ve son 10 dakikanın mini grafiği.
- Sağ tık menüsü: Paneli aç, Duraklat, Windows ile başlat, Çıkış.
- SQLite'a toplu kayıt, rollup ve saklama süresi kuralları.
- Kendi kaynak tüketimini panelin altında gösteren küçük satır.

**v1: Sistem sağlığı**

- Geçmiş görünümü: 24 saat, 7 gün ve 30 gün. Sensör seçimi ve min/ort/max değerleri.
- Sıcaklık kayması: Aynı yük kovasında (örneğin GPU %90–100) haftalık ortalama sıcaklık, önceki 4 haftaya göre 5 °C'den fazla arttıysa uyarı verir.
- Throttling tespiti: Sıcaklık sınırı veya güç sınırı nedeniyle frekans düşüşleri olay olarak kaydedilir.
- Disk sağlığı: SMART özniteliklerinde değişim, SSD aşınma yüzdesi, NVMe sıcaklığı.
- RAM baskısı ve boştaki anormal yük (örneğin sistem boştayken GPU %30'un üzerinde).
- Oyun oturumu özeti: süre, ortalama/maks sıcaklık, throttling süresi, en yüksek güç tüketimi.
- Windows bildirimi (toast) ile uyarılar ve sessiz saatler.

**v2: Ekstralar**

- CSV ve JSON dışa aktarma.
- İsteğe bağlı kaynaklar: NVML (NVIDIA'ya özel ayrıntılar), HWiNFO paylaşımlı belleği.
- Haftalık sağlık raporu (tek sayfalık HTML).
- Tema (açık/koyu, Windows 11 Mica), Türkçe ve İngilizce arayüz.
- Taşınabilir mod ve otomatik güncelleme kontrolü (yalnızca kullanıcı açarsa).

## Performans bütçesi ve ölçüm

Bu bütçe bir "istek" değil, kabul kriteri. Herhangi bir değeri aşan değişiklik birleştirilmez.

| Metrik | Panel kapalı | Panel açık | Nasıl ölçülür |
| --- | --- | --- | --- |
| Ortalama CPU | < %0,3 | < %2 | PerfProbe, 10 dk ortalama, `Process.TotalProcessorTime` |
| Anlık CPU tepesi | < %1 (tek çekirdek) | < %5 | ETW / PerfProbe |
| Bellek: özel çalışma kümesi (Görev Yöneticisi "Bellek" sütunu; karar 15.12.2026) | < 60 MB | < 120 MB | Öz test (--selftest) |
| Disk yazma | < 2 MB/saat | aynı | Veritabanı dosya boyutu artışı |
| GPU | %0 | panel çizimi dışında %0 | Görev Yöneticisi, GPU motoru |
| Oyunda FPS farkı | ölçüm hatası içinde (< %1) | — | Aynı sahnede 3 tekrar, açık/kapalı |

**Uygulama kuralları**

- Örnekleme döngüsünde `async` zinciri, LINQ ve bellek ayırma yok. Önceden ayrılmış diziler kullanılır.
- LHM'de yalnızca gereken donanım türleri açılır (`IsCpuEnabled` vb.). Her tikte `hardware.Update()` sadece hızlı kademedeki donanımlar için çağrılır.
- İşlem listesi 30 saniyede bir taranır. Panel kapalıyken hiç taranmaz, sadece eşik aşılırsa taranır.
- Süreç önceliği `BelowNormal`. Toplayıcı iş parçacığının önceliği `Lowest`. Windows 11'de EcoQoS (Efficiency Mode) açılır.
- Panel kapanınca pencere yok edilir ve bellek kırpılır (`SetProcessWorkingSetSize`).
- Tam ekran bir uygulama algılandığında simge güncelleme sıklığı 2 saniyeden 10 saniyeye düşer. Kayıt devam eder.
- `nvidia-smi` gibi harici komutlar ve WMI sorguları örnekleme döngüsünde yasak.

## Yol haritası

Yedi faz var. Her faz çalışan bir sürümle biter ve bir sonraki faz, öncekinin kabul kriterleri geçmeden başlamaz. Akşamları çalışıldığında tahmini toplam süre 6–8 hafta.

1. **Faz 0: İskelet (1–2 gün).** Çözüm yapısı ve CI (GitHub Actions, windows-latest).
    - [ ] `dotnet build` ve `dotnet test` CI'da yeşil
2. **Faz 1: Sensör okuma (3–4 gün).** `ISensorSource`, `LhmSource`, `PdhSource` ve sensörleri konsola döken bir `--dump` modu.
    - [ ] Kendi PC'nde CPU/GPU sıcaklığı, yükü, VRAM ve gücü okunuyor
    - [ ] PawnIO kurulu değilse uygulama çökmeden "sınırlı mod" ile çalışıyor
3. **Faz 2: Toplayıcı + kayıt (3–4 gün).** `SamplerService`, `RingBuffer`, `BatchWriter`, rollup ve saklama süresi.
    - [ ] 24 saat kesintisiz çalışma, veritabanı < 50 MB
    - [ ] Performans bütçesi "panel kapalı" sütununu geçiyor
4. **Faz 3: Tepsi + panel = MVP (5–7 gün).** Dinamik simge, panel, sağ tık menüsü, Görev Zamanlayıcı ile otomatik başlatma. Ek (kullanıcı isteği): panelde ve menüde "Tanı verisini kopyala"; metin yalnızca veri içerir (son 10 dk özeti + en çok kaynak kullanan 5 işlem), hazır soru veya kullanıcı/bilgisayar adı yoktur.
    - [ ] Panel 150 ms'nin altında açılıyor
    - [ ] Oyunda FPS testi geçiyor
5. **Faz 4: Sağlık motoru (5–7 gün).** Taban çizgisi, kayma, throttling, SMART, olaylar ve bildirimler.
    - [ ] Kaydedilmiş sahte veriyle tüm kurallar için birim testleri
    - [ ] Yanlış alarm: normal bir haftada en fazla 1 uyarı
6. **Faz 5: Geçmiş ve oyun oturumları (4–5 gün).** 24 sa/7 g/30 g görünümleri, oturum algılama ve özet.
    - [ ] 30 günlük sorgu 200 ms'nin altında
7. **Faz 6: Paketleme ve sürüm (2–3 gün).** Bağımsız (self-contained) ve ReadyToRun klasör yayını (tek dosya değil: yükseltilmiş süreç %TEMP%'ten DLL yüklemesin), Inno Setup, kurulum/kaldırma, README ve GitHub Release.
    - [ ] Temiz bir Windows 11 VM'de sıfırdan kurulum çalışıyor
    - [ ] Kaldırınca zamanlanmış görev ve veriler (sorulursa) siliniyor

v2 özellikleri, MVP birkaç hafta kendi PC'nde sorunsuz çalıştıktan sonra önceliklendirilecek.

## Riskler ve açık sorular

En büyük risk sürücü ve yetki tarafında. PawnIO gerektiren sıcaklık sensörleri olmadan uygulamanın değerinin yarısı kayboluyor.

| Risk | Etki | Önlem |
| --- | --- | --- |
| PawnIO kurulu değil veya kullanıcı kurmak istemiyor | CPU sıcaklığı ve bazı anakart sensörleri okunamaz | Sınırlı mod. İlk açılışta neyin eksik kaldığını açıklayan tek bir ekran gösterilir. GPU verileri sürücü API'leriyle yine okunur |
| Anti-cheat yazılımları (Vanguard, EAC) sürücü tabanlı izlemeyi sorun edebilir | Oyun açılmaz veya uyarı verir | Overlay ve enjeksiyon yok. Popüler oyunlarda Faz 3'te test edilir. Gerekirse "oyun sırasında düşük seviye sensörleri durdur" seçeneği eklenir |
| Yönetici yetkisiyle çalışan bir uygulama | Bir güvenlik açığının etkisi büyük olur | Ağ erişimi yok. Kurulum `Program Files` altına yapılır. DLL'ler yalnızca uygulama klasöründen yüklenir. Her PR kod incelemesinde bu açıdan denetlenir |
| LHM ön sürümlerinde API değişiklikleri | Derleme kırılır veya sensör adları değişir | Sürüm sabitlenir. Sensör eşleştirme tablosu ve yükseltme testi tutulur |
| Sensör değerleri anakarttan anakarta farklı | Yanlış alarm | Taban çizgisi kendi geçmişine göre hesaplanır, mutlak eşik kullanılmaz |
| Kod imzası yok | SmartScreen uyarısı | Kişisel kullanım için kabul edilebilir. Yayınlamak istersen v2'de imza sertifikası düşünülür |

**Açık sorular**

- GPU markan ne? NVIDIA ise v2'deki NVML kaynağı öne alınabilir.
- Uygulama yalnızca senin için mi, yoksa GitHub'da açık kaynak olarak yayınlanacak mı? Yayınlanacaksa lisans seçilmeli. LHM MPL-2.0, bu yüzden MIT veya MPL-2.0 uyumlu.

