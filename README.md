<p align="center">
  <img src="Assets/aegiscore_logo.png" alt="AegisCore Pro Logo" width="120" />
</p>

<h1 align="center">AegisCore Pro v7.0.0</h1>

<p align="center">
  <b>Güvenli, Hızlı ve Sıfır Bloatware Windows Sürücü, Sistem Sağlığı &amp; Sızma Kalkanı</b><br/>
  <i>Safe, fast, zero-bloatware Windows Driver Manager, Hardware Health Monitor &amp; Intrusion Shield (.NET 10 WPF)</i>
</p>

<p align="center">
  <a href="https://github.com/mervenur8100/AegisCore-Pro/releases/latest">
    <b>⬇ Son Sürümü İndir (Windows 10/11 64-bit — Kurulumsuz Hazır ZIP)</b>
  </a>
</p>

---

## Hızlı İndirme & Otomatik Güncelleme
1. **[Releases](https://github.com/mervenur8100/AegisCore-Pro/releases/latest)** sayfasından `AegisCore-Pro-win-x64.zip` dosyasını indirin.
2. ZIP'i klasöre çıkarıp **`AegisCore.exe`** dosyasına çift tıklayın *(hiçbir ek kurulum gerekmez)*.
3. Yeni bir sürüm yayınlandığında **AegisCore Pro** otomatik olarak bildirim verir ve tek tıkla kendini günceller.

---

## Öne Çıkan Özellikler

### 1. WHQL İmzalı Sürücü & Sistem Güncelleme Merkezi
- **Resmi Kaynaklar:** Yalnızca resmi **Windows Update API** (`Microsoft.Update.Session`), **Windows Defender** güvenlik tanımları ve **Winget** üzerinden güncelleme tarar ve kurar.
- **Canlı İndirme & Kurulum Kuyruğu:** Genel ilerleme yüzdesi (`%`), tahmini kalan süre (**ETA**), aktif indirilen/kurulan öğe, sıradaki paketler, **Duraklat / Devam Et** ve **İptal Et** desteği.
- **Akıllı Hata Teşhisi & Masaüstü Bildirimi:** Kurulamayan paketlerin hata kodlarını Türkçe açıklar ve adım adım çözüm önerilerini sistem tepsisi bildirimi olarak iletir.
- **Donanım Kimliği (`Hardware ID`) & Güncelleme Geçmişi:** Her aygıtın `PCI\VEN_...` kimliğini gösterir, Microsoft Update Kataloğu araması sunar ve tüm kurulum geçmişini saklar.

### 2. Onaylı Eski Sürücü Temizliği, Yedekleme Kasası & Çevrimdışı Paket
- **Zorunlu Yedekleme Garantisi:** Eski veya kullanılmayan üçüncü parti OEM sürücüleri kaldırılmadan **önce** `pnputil /export-driver` ile yerel Yedekleme Kasasına kaydedilir; yedek alınamazsa silme otomatik iptal edilir.
- **Tek Tıkla Geri Dönüş & Sistem Geri Yükleme Noktası:** Kurulum öncesi otomatik Windows Geri Yükleme Noktası oluşturma ve kasadan tek tıkla eski sürücüye dönme.
- **Çevrimdışı Sürücü Paketi (Offline Pack):** İnternetsiz ortam veya format sonrası için tüm aktif sürücüleri hazır kurulum betiğiyle USB/klasöre aktarır ve klasörden çevrimdışı kurar.

### 3. Anlık Donanım Envanteri, Sağlık Yüzdeleri (%) & Canlı Grafikler
- **Sıfır Bekleme:** Yerel Win32 ve salt-okunur Kayıt Defteri üzerinden açılışta (< 20 ms) işlemci, ekran kartı, anakart/BIOS, RAM, diskler, ağ, ses, pil, Defender, Güvenlik Duvarı, Secure Boot ve TPM durumunu gösterir.
- **Bileşen Bazlı Sağlık Yüzdeleri (%):** CPU, GPU, Anakart & BIOS, RAM, SSD/HDD (SMART & yıpranma), Ağ, Ses ve Pil (`Wh`) sağlık kartları.
- **60 Saniyelik Canlı Grafikler:** Anlık CPU %, RAM %, Ağ İndirme/Yükleme hızı ve NVIDIA GPU sıcaklığı (`°C`).

### 4. Kaynak Monitörü, RAM Rahatlatma, Güç Modları & Turbo Hızlandırma
- **Kaynak & Süreçler:** En çok RAM, CPU ve Ağ/Disk G/Ç kullanan uygulamaları anlık listeler.
- **Tek Tuşla Gereksizleri Kapat (Turbo):** Kritik sistem süreçlerine dokunmadan gereksiz Windows arka plan uygulamalarını kapatır ve `EmptyWorkingSet` ile güvenli RAM rahatlatma uygular.
- **Performans & Güç Modları:** Resmi `powercfg` ile **Yüksek Performans / Dengeli / Güç Tasarrufu** geçişi.

### 5. Sızma & Tehdit Kalkanı (Sürekli Arka Plan İzleme)
- Her 5 dakikada bir salt-okunur olarak taklit sistem süreçlerini, imzasız çekirdek sürücülerini, dosyasız WMI aboneliklerini (`root\subscription`), şüpheli başlangıç kayıtlarını ve canlı dış TCP bağlantılarını denetler.
- Satıra çift tıklayarak **Canlı TCP Soket & Dijital İmza İnceleme Modalı**, tek tıkla **Windows Defender Çekirdek Taraması** ve **Salt-Okunur `sfc /verifyonly`** doğrulaması sunar.

### 6. Cyber-Glass v7.0 Arayüzü, Oyun Bileşenleri & Gizli Arka Plan CMD Motoru
- **Cyber-Glass Luxury OS & 10 Canlı Tema:** Çerçevesiz (`WindowChrome`) cam başlık çubuğu, Windows 11 Mica/Acrylic & duvar kağıdı renk senkronizasyonu, **5 Soft** (*İnci Gün Işığı Açık* dahil) ve **5 Belirgin** tema, Cam Onay Modalları ve sağ alt Toast bildirimleri.
- **VEN/DEV Eşleştirmesi, Yoksayma Listesi & Çevrimdışı Ağ Paketi:** Benzersiz Donanım Kimliği (`VEN/DEV`) bazlı WHQL tarama, SHA-256 + Defender + Bloatware filtresi, sürüm sabitleme (**Ignore List**) ve format sonrası Wi-Fi/Ethernet/Bluetooth kurtarma paketi.
- **Oyun Kütüphaneleri & Gizli CMD (`Python / pip / npm / Winget`):** DirectX, Visual C++ 2013–2022, .NET ve OpenAL tamamlayıcı; ayrıca ekranda siyah pencere açmadan Python `pip`, `npm` ve Winget paketlerini arka planda güncelleyip uygulama içi canlı terminale aktaran CMD motoru.

---

## Güvenlik İlkeleri
- `System32` veya çekirdek Windows dosyalarına asla doğrudan müdahale edilmez.
- Varsayılan olarak **Yönetici izni olmadan (Salt-Okunur Mod)** açılır; yalnızca kurulum, temizlik veya geri yükleme yaparken Yönetici izni ister.
- Yapılan her işlem **İzleme & Denetim Günlüğü** sekmesinde şeffaf biçimde kaydedilir.

## Kurulum ve Derleme

### Gereksinimler
- Windows 10 / Windows 11 (64-bit)
- [.NET 10.0 SDK](https://dotnet.microsoft.com/download) (Windows Desktop Runtime)

### Kaynak Koddan Çalıştırma
```powershell
git clone https://github.com/mervenur8100/AegisCore-Pro.git
cd AegisCore-Pro
dotnet build -c Release
```

## Lisans
Bu proje [MIT Lisansı](LICENSE) altında açık kaynak olarak sunulmaktadır.
