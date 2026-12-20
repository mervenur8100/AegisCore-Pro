# AegisCore Pro v7.0 — Antigravity UI/UX Yeniden Tasarım Yönergesi
> **Hedef Estetik:** Cyber-Glass Luxury Desktop OS  
> **Hedef Proje Klasörü:** `DriverGuard` (`AegisCore.exe` / `Assets/aegiscore.ico`)  
> **Kapsam:** Mevcut arka plan (backend, Windows API, WMI, sürücü motoru, ağ tarayıcı, yedekleme ve denetim günlüğü) mantığına **dokunmadan** uygulamanın tüm **10 sayfasını**, pencere çerçevesini, tema motorunu, diyaloglarını ve mikro animasyonlarını baştan sona üst düzey UI/UX standartlarında yeniden tasarlamak.

---

## 0. KRİTİK KURALLAR & BACKEND KORUMA SÖZLEŞMESİ

Antigravity, herhangi bir dosyayı düzenlemeden önce şu 4 kuralı kesin olarak uygulamalıdır:

1. **Teknolojiyi Otomatik Algıla (Önce Oku, Sonra Kodla):**  
   Proje kök dizinini (`DriverGuard`) tara ve mevcut teknolojiyi tespit et:
   - `*.csproj` / `*.xaml` → **C# WPF (.NET)** veya **WinUI 3**
   - `package.json` + `electron` → **Electron (HTML/CSS/JS veya React)**
   - `src-tauri/` → **Tauri (Rust + Web UI)**
   - `*.py` (`PyQt6`, `PySide6`, `customtkinter`, `pywebview`) → **Python Masaüstü**
   - `WebView2` hibrit proje → **C# + HTML/CSS/JS Arayüz**
2. **Mevcut İş Mantığını %100 Koru:**  
   - Donanım/WMI tarama servisleri, `pnputil` / Driver Store OEM `.inf` okuma-yedekleme-kaldırma komutları, Windows Defender tarama tetikleyicileri, canlı TCP soket ve süreç (`PID`, CPU, RAM, G/Ç) dinleyicileri, güç planı (`powercfg`) değişimi, RAM temizleme çağrıları, Geri Yükleme Noktası oluşturma ve Denetim Günlüğü kayıt motoru **aynen korunmalıdır**.
   - Var olan hiçbir veri bağlaması (binding), IPC kanalı, sinyal/slot veya komut adı silinmemeli; yalnızca görsel katman ve UX akışları yenilenmelidir.
3. **Sıfır Klasik Windows Uyarı Penceresi:**  
   `MessageBox.Show`, `alert()`, `confirm()`, `QMessageBox` gibi sistem varsayılanı gri/sert açılır pencerelerin **tamamı kaldırılmalı**, yerine uygulamanın kendi **Buzlu Cam Onay Modalı (Glass Confirm Modal)** ve sağ alt köşeden kayarak açılan **Cam Bildirim Kartları (Toast Notifications)** kullanılmalıdır.
4. **Tek Kaynak Tasarım Tokenları:**  
   Bu paketle birlikte gelen `design-tokens.json` dosyasındaki tüm renk, tipografi, yarıçap, blur ve tema değerleri tek gerçek kaynak (Single Source of Truth) olarak kullanılmalıdır.

---

## 1. GÖRSEL KİMLİK & CYBER-GLASS LUXURY OS TASARIM SİSTEMİ

### 1.1 Tipografi & Sayısal Hizalama
- **Arayüz Yazı Tipi:** `Plus Jakarta Sans` (yoksa `Segoe UI Variable` / `Inter`).
- **Teknik Veri Yazı Tipi:** `JetBrains Mono` (yoksa `Cascadia Code` / `Consolas`) — tüm **PID**, **IP:Port**, **Sürüm numaraları**, **OEM `.inf` adları**, **% sağlık oranları**, **CPU/RAM/Ağ telemetrisi** ve **zaman damgaları** için zorunlu olarak `tabular-nums` (sabit genişlikli rakam) kullanılmalıdır.

### 1.2 Yüzey Hiyerarşisi & Cam Efekti
- **Katman 0 (Arka Plan & Aurora):** Derin koyu baz zemin (`bgBase`) + arka planda çok düşük opaklıklı (`%8–%14`), yumuşak hareketli 2–3 radyal aurora ışık lekesi (seçili temanın `aurora` renklerinden beslenir).
- **Katman 1 (Sol Gezinme Paneli):** `248px` sabit genişlik, buzlu cam yüzey (`blur: 24px`), sağ kenarda `1px` yarı saydam specular ayırıcı çizgi.
- **Katman 2 (Cam Kartlar):** `14px` köşe yuvarlatma, yarı saydam dolgu (`bgElevated`), `1px` üst/kenar ışık kırılma çerçevesi (`rgba(255,255,255,0.09)`), üzerine gelindiğinde hafif yukarı yükselme (`translateY(-2px)`) ve yumuşak vurgu parıltısı.
- **Katman 3 (Öncelikli CTA Butonlar):** Temanın `accentPrimary → accentSecondary` gradyanı, yumuşak dış parlama ve periyodik **shimmer (ışık süpürme)** animasyonu.

### 1.3 Teknolojiye Göre Cam & Pencere Uygulama Rehberi
- **C# WPF (.NET 8/9):** `WindowStyle="None"`, `AllowsTransparency="False"` + `WindowChrome` (aero snap ve gölgeyi korumak için), Windows 11 `DwmSetWindowAttribute` (`DWMWA_SYSTEMBACKDROP_TYPE = DWMSBT_MAINWINDOW` Mica / `DWMSBT_TRANSIENTWINDOW` Acrylic, `DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND`), `ResourceDictionary` ile canlı tema değişimi.
- **WinUI 3:** `ExtendsContentIntoTitleBar = true`, `MicaBackdrop` / `DesktopAcrylicBackdrop`, `ThemeResource` dinamik fırçalar.
- **Electron / Tauri / WebView2:** `frame: false` / `titleBarStyle: 'hidden'`, `-webkit-app-region: drag` özel başlık çubuğu, `backdrop-filter: blur(20px) saturate(160%)`, CSS Custom Properties (`:root[data-theme="..."]`) ile anlık geçiş.
- **Python PyQt6 / PySide6:** `Qt.FramelessWindowHint`, Windows DWM Acrylic/Mica çağrısı (`ctypes.windll.dwmapi`), dinamik QSS tema derleyici + `QGraphicsDropShadowEffect` + `QPropertyAnimation`.

---

## 2. ÖZEL DOKUNUŞLAR (TAMAMEN UYGULANACAK)

### Dokunuş 1: Çerçevesiz Cyber-Glass Özel Başlık Çubuğu (Frameless Title Bar)
- Standart Windows üst çubuğu tamamen gizlenir.
- **Sol:** `AegisCore` logosu (`Assets/aegiscore.ico`) + parlayan `PRO` rozeti + sürüm etiketi (`v7.0`) + alt başlık (`Sistem, Sürücü & Sızma Kalkanı`).
- **Orta (Sürüklenebilir Alan):** Pencereyi taşıma ve çift tıklama ile ekranı kaplama desteği + anlık durum hapı (ör. yeşil nabızlı `Sistem Korunuyor · 0 Tehdit`).
- **Sağ:**
  - `Geri Yükleme Noktası` ikincil cam buton (ikonlu)
  - `Tüm Taramayı Başlat` birincil shimmer gradyan buton (tıklanınca dönen tarama animasyonuna geçer)
  - Özel pencereler kontrol grubu: Küçült (`—`), Büyüt/Geri Al (`□`), Kapat (`×` — hover'da yakut kırmızı dolgu).

### Dokunuş 2: Windows 11 Mica/Acrylic & Dinamik Duvar Kağıdı Renk Senkronizasyonu
- Mevcut duvar kağıdı renk çıkarıcı korunarak pencere başlığı ve cam katmanlarına 3 modda uygulanır:
  1. **Duvar Kağıdı Yumuşak** (düşük doygunluklu zarif ton)
  2. **Duvar Kağıdı Canlı Vurgu** (belirgin canlı cam tonu)
  3. **Tema ile Birebir (Oksijen)** (tam bütünleşik tek parça görünüm)

### Dokunuş 3: Sıfır Klasik Uyarı Penceresi — Cam Modal & Toast Sistemi
- **Onay gerektiren tüm işlemler** (Turbo gereksiz süreç kapatma, şüpheli süreç/soket sonlandırma, eski sürücü silme, yedekten geri yükleme) karanlık bulanık arka plan (`backdrop-filter: blur(12px)`) üzerinde açılan **Cam Onay Modalı** ile yapılır.
- **Bilgilendirme bildirimleri** (RAM rahatlatma tamamlandı, tema uygulandı, rapor kopyalandı, sürücü kuruldu) sağ altta 3.5 saniyede otomatik kaybolan, ilerleme çizgili **Toast Kartları** olarak görünür.

### Dokunuş 4: Mikro Animasyonlar & Telemetri Cilası
- **Canlı Sağlık Reaktörü (Overview):** Dönen çok halkalı SVG/Vector dairesel gösterge; sağlık puanına göre rengi dinamik olarak değişir (`%90+` zümrüt/camgöbeği, `%70–89` kehribar, `<%70` yakut).
- **Canlı Sparkline Grafikleri:** CPU, RAM ve GPU/Ağ için yumuşak dolgulu (gradient area fill) akıcı eğri grafikler.
- **Satır İçi İlerleme Çubukları:** Sürücü indirirken/kurarken sayfa donmaz; ilgili tablo satırında parlayan cam ilerleme çubuğu akar.
- **Erişilebilirlik:** Düşük animasyon / `prefers-reduced-motion` desteği ve **İnci Gün Işığı (Açık)** temasında yüksek kontrast garantisi.

### Dokunuş 5: Akıllı Sol Kenar Çubuğu (Sidebar)
- **Üst Durum Kartı:** `Korumalı Salt-Okunur Mod` (mavi/camgöbeği kalkan ikonu + kısa açıklama: *"Onay olmadan sistemde değişiklik yapılmaz."*).
- **Grup 1 — YÖNETİM PANELİ:**
  1. `Genel Bakış`
  2. `Sürücü & Güncelleme` (bekleyen güncelleme varsa canlı sayısal rozet)
  3. `Sızma & Tehdit Kalkanı` (tehdit sayısına göre yeşil `0` veya kırmızı nabızlı rozet)
  4. `Sistem & Donanım`
  5. `Kaynak & Süreçler`
- **Grup 2 — BAKIM & KURTARMA:**
  6. `Eski Sürücü Temizliği` (temizlenebilir paket sayısı rozeti)
  7. `Yedekleme Kasası`
  8. `Bakım & Araçlar`
  9. `Temalar & Görünüm`
  10. `İzleme & Denetim Günlüğü`
- **Alt Sabit Alan:**
  - `Yönetici Modunda Aç` cam aksiyon butonu (kalkan/UAC ikonu; zaten yönetici ise `Yönetici Yetkisi Aktif` yeşil rozeti)
  - `Sürekli İzleme Her 60 dk` canlı yeşil nabız noktası + son tarama saati.
- **Aktif Sekme Göstergesi:** Sol kenarda parlayan `3px` dikey neon çubuk + yumuşak cam vurgu dolgusu.

---

## 3. SAYFA SAYFA DETAYLI YENİDEN TASARIM PLANI (10 SAYFA)

### Sayfa 1: Genel Bakış (Overview)
- **Üst Hero Satırı:**
  - Sol: **Sağlık Reaktörü** (dönen halka, ortalama donanım/güvenlik puanı ör. `%98`, sistem durumu özeti).
  - Sağ: 4 adet Cam KPI Kartı — `Güncel Sürücü` (yeşil kalkan), `Güvenlik Kalkanı` (`0 Tehdit`), `Donanım Sağlığı` (`%98 Mükemmel`), `Son Tarama` (saat + durum).
- **Hızlı Kontrol Satırı (2 Sütun):**
  - **Güvenli Bellek (RAM) Rahatlatma:** Anlık RAM doluluk çubuğu + parlayan `RAM'i Rahatlat` butonu + son işlemde kazanılan MB göstergesi.
  - **Performans & Güç Modu:** 3'lü cam segmentli geçiş kontrolü (`Yüksek Performans` | `Dengeli` | `Güç Tasarrufu`) + aktif plan etiketi.
- **Sistem & Güvenlik Satırı (2 Sütun):**
  - **Canlı Kaynak & Sistem Özeti:** Cihaz modeli, Windows sürümü, CPU modeli & yükü, RAM kullanımı (GB/GB + ince gradyan bar), C: ve M: disk doluluk barları.
  - **Güvenlik & Koruma Durumu:** Windows Defender, Güvenlik Duvarı, UZH Sezisel İleti, TPM 2.0 Güvenlik Yongası (yeşil onay hapları) + Çalışma Süresi & Son Başlatma (`JetBrains Mono`).
- **Canlı Telemetri Satırı (3 Sütun):**
  - `Canlı İşlemci Grafiği (60 sn)`
  - `Canlı Bellek Grafiği (60 sn)`
  - `Canlı GPU & Ağ Grafiği` (GPU %, indirme/yükleme KB/s)
- **Alt Durum Şeridi:** *"10 donanım bileşeni denetlendi — Ortalama Donanım Sağlığı %98"* + `Donanım Sağlık Kartlarına Git →` hızlı geçiş bağlantısı.

### Sayfa 2: Sürücü & Güncelleme Merkezi
- **Üst Sekme Çubuğu:** Cam hap sekmeler: `Bekleyen Güncellemeler` | `Yüklü Sürücüler & Donanım Kimlikleri` | `Güncelleme Geçmişi`.
- **Aksiyon & Filtre Araç Çubuğu:**
  - Sağda: `Eski Sürücüleri Güncelini Ara`, `Tümüyle Tara`, shimmer `Seçilenleri Güvenle Kur`.
  - Alt şerit: Kategori filtre hapları (`Tümü`, `Sürücü`, `Windows`, `Uygulama`), *"Kurulum öncesi otomatik geri yükleme noktası"* anahtarı, *"Resmi Sitesinden İndir"*, `Tümünü Seç`, `Yalnızca Sürücüler`, `Temizle`.
- **Veri Tablosu:** Modern ferah satır yüksekliği (`48px`), `WHQL İmzalı` yeşil rozet, mevcut sürüm → yeni sürüm ok gösterimi (`JetBrains Mono`), boyut, kaynak/hata nedeni ve kurulum sırasında satır içi cam ilerleme çubuğu. Güncelleme yoksa şık bir **"Tüm Sürücüler Güncel"** boş durum illüstrasyonu.

### Sayfa 3: Sızma & Tehdit Kalkanı
- **Hero Kalkan Bannerı:** Büyük animasyonlu durum kalkanı (*"Sızma veya Anomali Tespit Edilmedi"*) + tarama metrikleri (`Süreç`, `Çekirdek Sürücüsü`, `Başlangıç`, `WMI`, `TCP Bağlantısı`) + sağda `Defender Çekirdek Taraması` ve `Derin Sızma Taraması` butonları.
- **Üst Kart — Tespit Edilen Güvenlik, Kökkit & Çekirdek Sürücü Anomalileri:** Temizse sakin yeşil güven şeridi; tehdit varsa yüksek kontrastlı kart ve `Suçlu Şüpheli Süreci Sonlandır` (Cam Onay Modalı ile).
- **Alt Kart — Canlı Dış Ağ Bağlantıları & Sızma İzleyici (TCP):**
  - Canlı arama kutusu + Risk filtresi (`Tümü / Normal / Şüpheli`) + aktif bağlantı sayacı.
  - Tablo sütunları: `Risk` (renkli hap), `Süreç`, `PID` (mono), `Uzak IP:Port` (mono), `Durum` (`Established` vb.), `Çalıştırılabilir Dosya Yolu` (kısaltılmış + tooltip).
  - Satıra tıklandığında **Soket İnceleme Cam Modalı** açılır (tam dosya yolu, dijital imza durumu, uzak IP bilgisi ve `Bağlantıyı Kes` aksiyonu).

### Sayfa 4: Sistem, Model & Donanım Envanteri
- **Üst Şerit:** `Raporu Kopyala`, `Dosyaya Kaydet`, `Yeniden Tara` cam butonları.
- **Donanım Bileşen Sağlık Kartları (2 Sütunlu Bento Izgara):**
  - Her kartta kategori ikonu, bileşen adı (İşlemci, iGPU, dGPU, Anakart & BIOS, Bellek, Depolama C:, Depolama M:, Ağ Bağdaştırıcısı, Ses Aygıtı, Pil), sağ üstte `Mükemmel %98` parlayan rozet, tam genişlikte ince gradyan sağlık çubuğu ve alt satırda teknik özet (`JetBrains Mono`).
- **Detaylı Envanter Bölümü:**
  - Yan yana 2 cam kart: `Bilgisayar & İşletim Sistemi` + `Anakart, BIOS, İşlemci & Bellek` (temiz anahtar-değer satırları).
  - Altta tam genişlikte `Ekran Kartı, Depolama, Ağ ve Ses Aygıtları` tablosu (sağlık durumu yeşil `Healthy` / `Ready` haplarıyla).

### Sayfa 5: Canlı Kaynak & Süreç Monitörü
- **Üst Kontrol Şeridi:**
  - Canlı sıralama/filtre hapları: `En Çok RAM` | `En Çok CPU` | `En Çok Ağ / GÇ` | `Gereksiz Arka Planlar`.
  - Sağda: Anlık süreç arama kutusu, `Seçili Uygulamayı Kapat` ve shimmer vurgulu `Tek Tuşla Gereksizleri Kapat (Turbo)` butonu (tıklanınca kapatılacak süreç listesini ve tahmini kazanılacak RAM'i gösteren **Cam Onay Modalı** açılır).
- **Isı Çubuklu Süreç Tablosu:**
  - `Uygulama / Süreç` (ikon + ad), `PID`, `CPU (%)` (arka planında yüzdelik mikro ısı barı), `RAM` (MB + ısı barı), `Ağ / Disk G/Ç`, `Kategori` (`Uygulama` / `Sistem (Korumalı)` kilitli rozeti).

### Sayfa 6: Eski & Kullanılmayan Sürücü Temizliği
- **Üst Aksiyonlar:** `Dışarıya Tara` ve `Seçilenleri Yedekle & Kaldır` (önce otomatik yedek aldığını vurgulayan kalkan ikonuyla).
- **Filtre & Arama Şeridi:** `Tümü`, `Eski Sürüm`, `Kullanılmayan`, `Aktif Korumalı` + arama kutusu + `Tüm Temizlenebilirleri Seç`, `Yalnızca Eski Sürücüler`, `Seçimi Temizle`.
- **Güvenlik Garantisi Bilgi Bandı:** Yumuşak kehribar cam şerit (*"Hiçbir sürücü size sorulmadan silinmez. Silinecek her paket önce Yedekleme Kasasına kopyalanır."*).
- **OEM Paket Tablosu:** `Seç`, `Durum` (`Aktif (Korumalı)` kilit rozeti / `Temizlenebilir` kehribar rozet), `OEM Paketi` (`oemXX.inf`), `Orijinal INF`, `Sınıf`, `Sağlayıcı`, `Sürüm`, `Tarih`, `Açıklama`. Korumalı satırlarda seçim kutusu devre dışı ve kilit ikonlu olmalıdır.

### Sayfa 7: Yedekleme & Geri Yükleme Kasası
- **Üst Kasa Aksiyonları:** `Kasayı Aç`, `Çevrimdışı Paket Oluştur`, `Klasörden Çevrimdışı Kur`, `Geri Yükle`, `Sil`.
- **Özet & Toplu İşlem Barı:** Toplam yedek sayısı & boyut göstergesi (`0,00 MB`) + `Tüm Aktif OEM/inf Kasaya Yedekle`, `Tümünü Seç`, `Seçileni Temizle`.
- **Yedek Tablosu:** `Seç`, `Yedek Tarihi`, `OEM Adı`, `Orijinal INF`, `Sağlayıcı`, `Sürüm`, `Boyut`, `Yedekleme Nedeni`. Boş olduğunda kullanıcıyı ilk yedeği almaya yönlendiren şık bir boş durum kartı.

### Sayfa 8: Bakım & Araçlar
- **Bento Izgara Araç Kartları (2 veya 3 sütun):** Mevcut tüm bakım fonksiyonlarını (geçici dosya temizliği, Windows Update onarımı, sistem dosya doğrulama SFC/DISM, başlangıç yöneticisi, ağ/DNS sıfırlama, geri yükleme noktası yönetimi vb.) her biri ikonlu, kısa açıklamalı, tek tık aksiyonlu cam kartlar halinde sun.
- **Canlı İşlem Konsolu Çekmecesi:** Bir araç çalıştırıldığında kartın altında veya alt çekmecede `JetBrains Mono` ile anlık çıktı ve ilerleme çubuğu göster.

### Sayfa 9: Temalar & Görünüm Stüdyosu
- **Üst Kart — Pencere Başlığı Çubuğu (Title Bar) & Duvar Kağıdı Uyumu:**
  - 3 etkileşimli görsel önizlemeli kart (`Duvar Kağıdı Yumuşak`, `Duvar Kağıdı Canlı Vurgu`, `Tema ile Birebir (Oksijen)`) + sağda `Duvar Kağıdı Rengini Yenile` cam butonu.
- **SOFT TEMALAR (5 Kart — 3+2 veya esnek ızgara):**
  1. `Okyanus Anhrasit`
  2. `Kuzey Buzulu (Navil)`
  3. `Kadife Lavanta`
  4. `Adaçayı & Çam`
  5. `İnci Gün Işığı (Açık)`
- **BELİRGİN TEMALAR (5 Kart):**
  6. `Duvar Kağıdı Dinamik`
  7. `Obsidyen Siber`
  8. `Yakut Karbon`
  9. `Zümrüt Matris`
  10. `Kraliyet Gece & Altın`
- **Her Tema Kartında:** Mini pencere önizlemesi (sidebar + 2 mini kart + vurgu çubuğu), renk noktaları, başlık, kısa açıklama ve aktif temada parlayan `Aktif` rozeti. Tıklandığı anda tüm uygulama yeniden başlatılmadan canlı güncellenir ve **Denetim Günlüğü**'ne otomatik kayıt düşer.

### Sayfa 10: Sürekli İzleme & Güvenlik Denetim Günlüğü
- **Üst Cam Kart — Sürekli Arka Plan İzleme ve Bildirim Politikası:**
  - 5 adet modern kaydırıcı anahtar (Toggle Switch):
    - *Arka planda sürekli izleme aktif*
    - *Kapatınca sistem tepsisine küçült*
    - *Yeni güncelleme bulununca masaüstü bildirimi göster*
    - *Uygulama güncellemelerini (Winget) de tara*
    - *Windows açılışında sistem tepsisinde sessiz başlat*
  - Alt satır: `Kontrol Sıklığı` cam açılır menü (`15 dk / 30 dk / 1 Saat / 6 Saat`), `Ayarları Kaydet` birincil buton, `AegisCore Güncellemesini Denetle` ikincil buton.
- **Alt Cam Kart — Güvenlik & Şeffaflık Denetim Günlüğü:**
  - Arama kutusu + kategori filtresi + `Günlüğü Dışa Aktar` butonu.
  - Zaman çizelgesi estetiğinde tablo: `Saat` (mono), `Kategori` (renkli hap: `Tema`, `Güncelleme Tarama`, `RAM Rahatlatma`, `Sürücü Deposu`, `Güvenlik Kalkanı`), `İşlem`, `Durum` (`Başarılı` / `Bilgi` / `Uyarı`), `Detay`.

---

## 4. ANTIGRAVITY ADIM ADIM UYGULAMA PLANI

1. **Faz 1 — Proje Analizi:** `DriverGuard` klasöründeki teknolojiyi, giriş noktasını (`MainWindow`, `App`, `index.html`, `main.py` vb.) ve mevcut backend fonksiyonlarını haritala. Değiştirilmeyecek servis dosyalarını listele.
2. **Faz 2 — Tasarım Sistemi & Tema Motoru:** `design-tokens.json` değerlerini projenin stil yapısına (XAML ResourceDictionary / CSS Variables / QSS) aktar. 10 temanın tamamının çalışma zamanında (runtime) geçiş yaptığını doğrula.
3. **Faz 3 — Frameless Kabuk, Mica/Acrylic & Sidebar:** Özel başlık çubuğunu, pencere sürükleme/yeniden boyutlandırma davranışını, sol menüyü, Cam Modal ve Toast bildirim sistemini kur.
4. **Faz 4 — 10 Sayfanın Yeniden İnşası:** Tüm 10 sayfayı yukarıdaki spesifikasyona göre yeniden tasarla ve her birini mevcut backend veri kaynaklarına bağla.
5. **Faz 5 — Klasik Diyalog Temizliği & Mikro Animasyonlar:** Tüm native `MessageBox`/`alert`/`QMessageBox` çağrılarını Cam Modal veya Toast ile değiştir. Shimmer, Sağlık Reaktörü ve canlı grafikleri akıcılaştır.
6. **Faz 6 — Derleme & Doğrulama:** Projeyi hatasız derle, 10 sayfanın tamamını ve **İnci Gün Işığı (Açık)** dahil tüm temaları test et; hiçbir backend özelliğinin kırılmadığını doğrula.

---

## 5. ANTIGRAVITY'YE DOĞRUDAN YAPIŞTIRILACAK KOMUT

> Aşağıdaki metni kopyalayıp doğrudan Antigravity sohbetine yapıştırabilirsiniz:

```text
Bu projedeki mevcut backend, donanım tarama, sürücü yedekleme/kaldırma, ağ/TCP izleme, süreç yönetimi ve denetim günlüğü iş mantığımı %100 koruyarak arayüzü baştan sona yeniden tasarla.

1. Önce proje klasörünü tara ve kullandığım teknolojiyi otomatik algıla.
2. Tüm görsel kurallar, renk paletleri, 10 canlı tema, özel frameless cam başlık çubuğu, Windows 11 Mica/Acrylic uyumu, klasik uyarı pencerelerinin yerine Cam Modal/Toast kullanımı, mikro animasyonlar ve 10 sayfanın detaylı yeniden tasarımı için ana dizindeki `ANTIGRAVITY_UI_HANDOFF.md` ve `design-tokens.json` dosyalarını birebir referans al.
3. Uygulamayı adım adım (Faz 1'den Faz 6'ya kadar) eksiksiz uygula, derle ve tüm sayfaların hem koyu temalarda hem de "İnci Gün Işığı (Açık)" temasında okunaklı ve hatasız çalıştığını doğrula.
```
