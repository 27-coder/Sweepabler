<p align="center"><img src="src/Sweepabler/Assets/supurucu-polished.png" width="112" alt="Süpürücü logosu"></p>
<h1 align="center">Süpürücü · Sweepable’r</h1>
<p align="center">Hangi Windows uygulamalarını güncelleyeceğini tek pencereden seç.</p>
<p align="center">WinGet · Chocolatey · Scoop · Desteklenen resmî yükleyiciler</p>
<p align="center"><a href="https://github.com/27-coder/Sweepabler/releases/latest"><strong>↓ Windows x64 sürümünü indir</strong></a></p>
<p align="center">Türkçe · <a href="README.md">English</a> · Ücretsiz ve açık kaynak</p>

<p align="center"><img src="docs/media/update-tr.png" width="430" alt="Süpürücü Güncelle ekranı: gerçek uygulama simgeleri, ortalanmış başlık ve karlı pencere üstü"></p>

Süpürücü, eski uygulamaları bulur ve seçtiklerini günceller. İngilizce adı **Sweepable’r**, Able’r ailesinin ilk ürünü.

## Hemen dene

1. [Son Windows sürümünü](https://github.com/27-coder/Sweepabler/releases/latest) aç, **Windows x64 ZIP** dosyasını indir ve çıkar.
2. `Süpürücü.exe` dosyasını çalıştır, **Turkish** veya **English** seç ve ilk hazırlığın tamamlanmasını bekle.
3. **Morukları bul** ile tara, güncellemek istediğin uygulamaları seç ve **Süpür!** düğmesine bas.

İlk açılışta yönetici izni ister ve eksik WinGet, Git, Chocolatey ve Scoop araçlarını hazırlar. EXE henüz imzalı olmadığı için Windows uyarısı görebilirsin. Ayrıntılar [Çalıştırmak](#çalıştırmak) bölümünde.

## 18 saniyede arayüz

<p align="center"><img src="docs/media/interface-demo.gif" width="430" alt="Sweepable’r arayüz demosu: Güncelle, Sil, Yama ve Yedekle sayfaları ile başlık içi Süpürge Adam işlem animasyonları"></p>

Ekran görüntüleri ve demo, kurulu uygulamalar ve Windows yama kontrolleri salt okunur taranarak gerçek arayüzden hazırlandı; hiçbir güncelleme, kaldırma veya yama uygulanmadı. **Yedekle geliştirme önizlemesidir**; işlem düğmeleri henüz etkin değildir. Demo İngilizce arayüzü gösterir.

## Neler yapıyor?

- WinGet, Chocolatey, Scoop ve resmî indirme kaynaklarından oluşan katalog üzerinden güncelleme bulur.
- Doğrudan indirmelerde aynı anda üç yükleyiciye kadar indirir. Küçük indirmeler önce başlar; büyükler, küçük işler bitene kadar yavaşlar. Kurulumlar tek tek yapılır. Paket yöneticileri kendi indirmelerini yönetir.
- Python, Anaconda ve Miniconda gibi ilişkili uygulamaları birlikte gösterir. Sürümleri ve seçimleri ayrı kalır.
- **Korsan-aslanı!** ile seçtiğin uygulamaları güncelleme dışında tutar.
- Seçtiğin uygulamaları (Scoop, Chocolatey, MSI, WinGet veya resmî kaldırıcılarla) kaldırır, sonrasında geride kalan klasör, kırık kısayol ve kayıt defteri artıklarını kontrol etmen için önerir (kayıt defteri anahtarlarını önce `.reg` olarak yedekler), bozuk kaldırıcılar için Zorla Temizle sunar ve kilitli/inatçı dosyalar için süreç kapatma veya yeniden başlatmada silme seçenekleriyle büyük/çöp olabilecek dosyaları Geri Dönüşüm Kutusu'na göndererek temizler.
- Windows telemetrisini (ilkeler, servisler ve görevler), Copilot'u, Recall'u, Edge geri yükleme/arka plan yükünü (WebView2 korunarak), OneDrive'ı, reklamları ve gizli Windows kontrollerini `.reg` yedeği, bozulma takibi ve tek tıkla geri alma ile kapatır; seçilen yerleşik Windows bloat uygulamalarını kaldırır.
- İndirilen yükleyicileri kontrol eder ve güncelleme/temizlik geçmişini bilgisayarında saklar.
- **Süpürücü’yü süpür** düğmesiyle bu depodan kendini günceller.

Türkçe ve İngilizce kullanılabilir. Bekleme ve tarama sırasında başlık sade ve ortalanmış kalır; gerçek bir güncelleme, silme veya yama işlemi başladığında sol üst başlık yuvasında o sayfaya özel yüksek FPS 3D Süpürge Adam animasyonu oynar (Güncelle'de süpürür, Sil'de kavgaya gelen farklı şekilli uygulamaları pencereden dışarı tekmeler, Yama'da pencereyle uzun bir boks maçı yapar, Yedekle'de kalkanıyla sarı klasörleri kasaya korur).

Sağ üstteki küçük kırmızı gardıroba tıklayarak **Güncelle → Sil → Yama → Yedekle** alanları arasında geçiş yapabilirsin. Güncelle mevcut güncelleme araçlarını korur, Sil kurulu uygulamaları ve en büyük dosyaları inceleyip kaldırmanı sağlar, Yama ise Windows telemetrisini, bloat uygulamalarını ve gizli sistem kontrollerini yedekleyip geri alınabilir biçimde düzenler. Yedekle alanı şimdilik planlanan özellikleri gösterir; işlem düğmeleri etkin değildir.

## Çalıştırmak

**Windows x64 ZIP** dosyasını [son sürüm sayfasından](https://github.com/27-coder/Sweepabler/releases/latest) indir, çıkar ve `Süpürücü.exe` dosyasını aç.

İlk açılışta **Turkish** veya **English** seç. Hazırlık, eksik WinGet, Git, Chocolatey ve Scoop araçlarını kurup kontrol eder; ardından uygulama açılır. Dili daha sonra alttaki **Language** menüsünden değiştirebilirsin.

**Morukları bul** ile tara, güncellemek istediklerini seç ve **Süpür!** düğmesine bas. Açık bir uygulamayı zorla kapatmadan önce diğer pencerelerin üzerinde, önde görünen bir uyarıyla onay ister. Küçültülmüşse penceresini geri açar; varsayılan yanıt Hayır. Kabul etmeden önce çalışmalarını kaydet. Discord, güncelleme ve yeniden açılma davranışı nedeniyle kapsam dışında.

**Morukları bul**, geliştirme ön sürümleri dahil bu depoda Süpürücü için de güncelleme arar. Süpürücü normal uygulama listesine eklenmez; doğrulanmış daha yeni bir sürüm varsa **Süpürücü’yü süpür** yazısı yeşile döner. Bu düğmeye tıklayınca indirme doğrulanır, uygulama kapatılıp çalışan kopya değiştirilir ve yeniden açılır. **Süpürücü’yü sil** onaydan sonra o taşınabilir EXE’yi kaldırır; kayıtlı veriler ve kurulu araçlar kalır.

Mevcut kararlı sürüm **1.3.0**. Geliştirme devam ediyor. EXE henüz imzalı olmadığı için açarken Windows uyarısı görebilirsin.

## Sırada ne var?

Daha fazla uygulama desteği, yedekleme ve güvenli dosya parçalama. Bunlar henüz uygulamada yok.

## Neden Süpürücü?

Çoğumuz Windows’la başladık. Yıllar içinde işlerimiz, oyunlarımız, araçlarımız ve alıştığımız küçük şeylerle kendi düzenimizi kurduk. Linux veya macOS’a geçmek güzel geliyor ama bütün o ortamı taşımak başlı başına bir iş.

Süpürücü, Windows’ta kalanlar için. O düzende kullandığın uygulamaları güncel tutmakla başlıyor.

## Kaynak ve veriler

Süpürücü WPF ve .NET 10 kullanır. Uygulama kodu [src/Sweepabler](src/Sweepabler) içinde. Ayarlar, geçmiş ve indirilen dosyalar `%LOCALAPPDATA%\Supurucu` altında tutulur. Hesap ya da arka plan servisi yok.

Kaynak kod [MIT lisansıyla](LICENSE) açık. Katkılara da açık.

Geliştiriciler: [27-coder](https://github.com/27-coder) ve [umutkkgz](https://github.com/umutkkgz).
