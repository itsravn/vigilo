# Faz 4: Sağlık motoru planı

Kurallar örnekleme iş parçacığında değil, düşük öncelikli kayıt iş parçacığında, bakımdan ayrı bir anda çalışır.
Her kural kaydedilmiş sahte veriyle test edilir; gerçek donanıma bağlı test yok. Hedef: normal bir haftada en fazla 1 uyarı.

## Bu PC'de (PawnIO yok, RTX 4050) ne çalışır

| Kural | Durum |
|---|---|
| GPU sıcaklık kayması | Çalışır (GPU yükü + sıcaklık var) |
| CPU sıcaklık kayması, CPU throttling | PawnIO gerekir; kurulursa kendiliğinden açılır |
| GPU throttling | Sezgisel (saat + yük + sıcaklık); nedeni kesin değil |
| RAM baskısı | Çalışır |
| Boşta anormal yük | Çalışır (son kullanıcı girişinden beri geçen süre eklenir) |
| Disk sağlığı (SMART/NVMe) | Muhtemelen çalışır; `--dump --storage` ile doğrulanacak |

## PR'lar (her biri tek başına birleşebilir, testleriyle)

1. **Altyapı:** olay tablosu genişletmesi (veritabanı v2, eski veri korunur), kural durumu, tekrar/bekleme süresi
   (aynı uyarı 24 saatte bir), sessiz saatler, tam ekranda erteleme.
2. **İlk kurallar ve bildirim:** RAM baskısı (son 20 dk'nın 15'inde ≥ %90), boşta yük (kullanıcı ≥ 10 dk boşta ve
   GPU ≥ 15 dk boyunca > %30). Bildirim mevcut tepsi bildirimiyle.
3. **Taban çizgisi ve sıcaklık kayması:** aynı yük kovasında son 7 gün ile önceki 4 hafta; fark > 5 °C ise uyarı,
   iki tarafta da en az 3 saat veri şartı. Günde bir kez değerlendirilir.
4. **Throttling olayları:** yük ≥ %90 iken GPU saati normalinin %85'inin altına iner ve ≥ 20 sn sürerse olay
   (termal / güç / diğer). Varsayılan: yalnızca kayıt, bildirim yok.
5. **Disk sağlığı:** 10 dakikada bir okunan ayrı yavaş kademe; aşınma %70/%90/%100, yedek alan < %10,
   NVMe ≥ 70 °C (3 okuma). Değer değişmedikçe diske yazılmaz.

## Varsayılanlar (değiştirmek istersen söyle)

- Sessiz saatler 23:00–08:00; sessiz saatte ve tam ekranda gelen uyarı sonra gösterilir.
- Kurallar 10 dakikada bir değerlendirilir (kayma günde bir).
- Olaylar şimdilik kayıtta; panelde gösterim Faz 5'teki geçmiş görünümüyle gelir.
- "Normal hafta" testi sentetik veriyle.

## Riskler

- Değerlendirme işi CPU tepesi yaratmamalı: iş başına < 20 ms CPU, öz testte ayrı ölçülür.
- Dizüstü GPU'larda saat sürekli oynar; throttling sezgisi gerçek veriyle ayarlanmalı.
- Mevsim, ortam sıcaklığı ve prize takılı/pil durumu kaymayı etkiler; bunun için veri yok.
- SMART okuması yönetici yetkisi isteyebilir ve uyuyan HDD'yi uyandırabilir.
