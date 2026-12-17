# Bilinen sorunlar

## Panel kapalı CPU tepesi bütçeyi aşıyor (karar: şimdilik bırakıldı, 15.12.2026)

Bütçe: tek çekirdek tepe < %1, 2 sn pencere (2 sn'de en fazla 20 ms CPU). Diğer bütün öz test maddeleri geçiyor.

Ölçümler (RTX 4050 Laptop, i7-13700H, PawnIO yok, `--cputest`):

| Durum | Tepe | %95'lik pencere | Ekran kartı okuması (en çok CPU) |
|---|---|---|---|
| Kademeli derleme açık | %4,7 (tepenin 71 ms'si JIT) | %2,33 | 30,7 ms |
| Kademeli derleme kapalı | %3,9 (JIT 0) | %2,32 | 36,1 ms |
| + `--no-nvml` deneyi | %2,3 | %1,55 | 14,5 ms |

Sebep: LibreHardwareMonitor'ın NVIDIA okuması. NVML ile her turda iki kez PCIe trafiği ölçülüyor (NVIDIA belgesine göre her biri 20 ms
örnekleme). NVAPI ve D3DKMT çağrıları da kalan ~14 ms'yi oluşturuyor.

Uygulanan çözüm (Faz 4, PC'de kısa testle doğrulanacak): NVIDIA kartları için LHM yerine doğrudan NVML okuyan hafif bir `NvmlSource`
(sıcaklık, yük, bellek, güç, saat, fan; PCIe yok). nvml.dll yalnızca `System32`'den tam yolla yüklenir; LHM NVIDIA
donanımını atlar, AMD/Intel LHM'de kalır. Açık sorular: sensör kimlikleri değişirse grafik geçmişi geçişte kopar;
kimlikte NVML indeksi mi PCI bus id mi; kayıp cihazda yeniden init; throttle nedenleri Faz 4 için eklensin mi.

Tanı araçları: `--cputest [dk]` (kısa CPU testi), `--no-nvml` (deney bayrağı), raporda "Tepe penceresi" ve
"Örnekleme parçaları" satırları.

## Disk sağlığı (Faz 4): sınırlar

- LHM'nin disk desteği bütçeyi aştığı için kullanılmıyor (kısa testte RAM 70 MB, tepe %9,3: PCI kimlik listesi,
  arka plan iş parçacıkları, JIT). Yerine NVMe standart sağlık sayfası Windows'un kendi sürücüsünden
  (IOCTL_STORAGE_QUERY_PROPERTY, protokole özel sorgu) 10 dk'da bir okunuyor; ek kütüphane yok.
- Yalnızca NVMe diskler izleniyor. SATA SSD ve HDD'lerde aşınma alanları üreticiye özel; şimdilik izlenmiyor.
  HDD'lere sorgu gitmediği için uyandırılmıyorlar.
- Yönetici yetkisi yoksa disk açılamaz; disk sağlığı sessizce kapalı kalır.

## Kısa test sonucu (17.12.2026, NVML okuyucusu ve NVMe disk okuyucusuyla)

- Ortalama CPU %0,02, RAM 39 MB, disk 0,73 MB/saat; NVIDIA okuması tur başına 0,5 ms (önce ~39 ms).
- 2 sn pencerelerin %95'i en çok %0,78. Bütçeyi aşan tek pencere sağlık değerlendirmesinin ilk çalışmasıydı
  (484 ms CPU, 582 ms JIT, tek seferlik). İlk değerlendirme açılış ısınmasına (15. sn) alındı.
  Dağıtım paketinde ReadyToRun ile bu derleme maliyeti de büyük ölçüde kalkar.
