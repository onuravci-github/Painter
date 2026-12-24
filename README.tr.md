<p align="center"><img src="docs/painter-icon.png" width="128" alt="Painter icon"></p>

# Painter

[English](README.md) · **Türkçe**

Painter, Windows için hızlı ve kolay bir resim düzenleyicidir. Katmanlarla çizip boyayın, fotoğraf düzenleyin, yazı ve şekil ekleyin,
kolaj yapın, basit 3B nesnelerle oynayın — yerel yapay zekâyla tek tıkla nesne seçin ya da arka planı kaldırın.

![Painter](docs/painter-tr.png)

![3D](docs/scene-tr.png)

## Özellikler

- **Boyama:** yuvarlak fırça, yumuşak fırça, renk karıştırıcı, ıslak boya, suluboya, mürekkepli kalem, işaretçi, kurşun kalem, silgi; iki renk (sol / sağ fare tuşu), kova, damlalık.
- **Katmanlar:** ekle, sırala, gizle, opaklık, birleştir; resimleri sürükleyip katman olarak ekle; saydam tuval. Bir nesneye tıklayınca katmanı seçilir; her nesnenin çerçevesinde boyutlandırma, genişletme, damgalama ve döndürme tutamaçları var. Yeni şekiller seçili katmana eklenir (istersen kendi katmanlarına); 3B nesneler hep nesne olarak kalır.
- **Seçim:** dikdörtgen, elips, kement, sihirli değnek; taşı, çevir, aynala, yeni katmana kes.
- **Sihirli seçim (yapay zekâ):** fareyle nesnenin üstüne gel ve tıkla — SAM 2.1 temiz kenarlarla seçer.
- **Arka planı kaldır (yapay zekâ):** tek tık; yumuşak kenar; geri alınabilir.
- **Yazı, şekil ve vektör çizimler** sonradan da düzenlenebilir.
- **3B sahne:** bütün 3B nesneler tuvalinle aynı dünyada, doğru derinlik ve ışıkla boşlukta durur. Projede hep 3B nesne olarak kalırlar; istediğin an herhangi birini yeniden seçebilirsin. Basıp sürükleyince nesne oluşur, tıklayınca seçilir. Kamerayı döndür, kaydır, yakınlaştır; nesneyi çerçevesinin etrafındaki düğmelerle çevir, eğ, genişlet, büyüt, yaklaştır ya da uzaklaştır, orada boya; görünümü resim olarak kaydet.
- **Kolaj:** hazır şablonlar ya da serbest boyut; fotoğrafları hücrelere bırak, her birini kaydır, yakınlaştır ve döndür; istediğin arka plan rengi. Çizim hücrelerin içinde kalır.
- **Tuval:** kırp, boyutlandır, döndür, yeniden örnekle.
- **Gezgin'den toplu boyutlandırma:** resimleri seç → sağ tık → *Painter ile yeniden boyutlandır* (yüzde ya da piksel, sığdır / doldur / kenar / esnet, biçim, kalite).
- **Güvenli:** sınırsız geri al/yinele, otomatik kurtarma dosyası, katmanları koruyan proje dosyası (`.painter`; eski `.resim` projeleri de açılır). Hiçbir dosyanın üzerine sessizce yazılmaz: kaydederken ad ve klasör sorulur, Hızlı kaydet (Ctrl+E) her zaman yeni bir dosya adı seçer.
- **Bildirimler:** Painter arka plandayken kaydetme, dışa aktarma, toplu boyutlandırma ya da model indirme bitince ekranın sağ altında küçük resimli bir bildirim çıkar. Odağı almaz, tam ekran uygulamalarda ve Rahatsız Etmeyin'de susar, ayarlardan kapatılabilir (ayarlar menüsü → Bildirimler).
- **Temalar, arayüz boyutu, İngilizce / Türkçe.**

| Arka planı kaldır | Kolaj |
|---|---|
| ![Arka planı kaldır](docs/remove-bg-tr.png) | ![Kolaj](docs/collage-tr.png) |

## Sistem gereksinimleri

- Windows 10 ya da 11, 64 bit
- .NET 10 Desktop Runtime (yoksa kurulum Microsoft'tan indirip kurar)
- Bu sürümde ölçülen RAM (Windows 11, 32 GB, RTX 4090):
  - boştayken **~150 MB** (1600×1067 bir fotoğraf açıkken de)
  - Sihirli seçim kullanılırken **~0,8 GB**, arka plan kaldırılırken **en çok ~1,9 GB** (bellekte aynı anda tek yapay zekâ modeli tutulur)
  - 3 dakika boşta kalınca modeller bırakılır (~0,65 GB)
  - kullanılabilir ekran kartı yoksa yapay zekâ işlemciyle çalışır: arka plan kaldırma kısa süre ~5 GB'a kadar çıkabilir
- DirectX 12 destekli ekran kartı yapay zekâ araçlarını hızlandırır ve RAM kullanımını düşürür (DirectML; Painter en çok video belleği olan kartı seçer); yoksa işlemciyle çalışır.
- Disk: uygulama için yaklaşık 43 MB (kurulum dosyası: 19 MB), iki yapay zekâ modeli indirilirse ayrıca 335 MB.

## Kurulum

1. [Releases](../../releases) sayfasından `Painter-0.0.3-Setup.exe` dosyasını indirip çalıştırın.
2. Painter `Program Files\Creaps\Painter` klasörüne kurulur (Windows bir kez yönetici izni ister).
3. Kurulum dosyası imzasız olduğu için Windows SmartScreen *“Windows bilgisayarınızı korudu”* diyebilir.
   **Ek bilgi → Yine de çalıştır**'a tıklayın.

Kurulum isterseniz masaüstü kısayolu da ekler, başka bir klasör seçmenize izin verir ("Değiştir"). Resimlerin sağ tık menüsüne
"Painter ile düzenle" ve "Painter ile yeniden boyutlandır" eklenir. *Ayarlar → Uygulamalar*'dan kaldırabilirsiniz: sağ tık kayıtları silinir;
ayarlarınız ve indirilen modeller yalnızca "Ayarlarımı ve verilerimi de sil" işaretlenirse silinir. Resimleriniz ve projeleriniz asla silinmez.

### Güncellemeler

Painter günde bir kez yeni sürüm olup olmadığına bakar (*ayarlar menüsü → Güncellemeler → Otomatik denetle*, varsayılan açık) ya da
**Güncellemeleri denetle**'ye tıklayınca bakar. Yeni sürüm varsa küçük bir bildirim yenilikleri gösterir: **Güncelle**, **Sonra**, **Bu sürümü atla**.
Güncelle, Painter'ı kapatır (kaydedilmemiş çalışma kurtarma dosyasına yazılır ve sonra geri getirilmesi önerilir), yeni sürümü kurar ve yeniden açar;
ayarlarınız, resimleriniz ve modelleriniz korunur. Denetim yalnızca GitHub'a en son sürümü sorar; sizinle ya da resimlerinizle ilgili hiçbir şey gönderilmez.

## İsteğe bağlı bileşenler: yapay zekâ modelleri

Yapay zekâ modelleri büyük oldukları için kuruluma **dahil değildir**. *Sihirli seçim* ya da *Arka planı kaldır* ilk kez kullanıldığında
Painter modeli indirmek isteyip istemediğinizi sorar. İndirilen dosya denetlenir (boyut + SHA-256); yarıda kalan indirme geride bozuk dosya bırakmaz.
Her şey bilgisayarınızda çalışır; resimleriniz hiçbir yere gönderilmez.

Modellerin kaynakları ve lisansları yukarıdaki İngilizce tablodadır (SAM 2.1: Apache-2.0, BiRefNet: MIT).
Modeller `%LOCALAPPDATA%\Creaps\Painter\models` klasörüne kaydedilir.

## Mac'te Painter

- Sürüm sayfasından `Painter-<sürüm>-Mac-arm64.dmg` (Apple Silicon: M1 ve sonrası) ya da `Painter-<sürüm>-Mac-x64.dmg` (Intel) dosyasını indir,
  aç ve Painter'ı Uygulamalar'a sürükle. macOS 14 veya sonrası gerekir.
- Painter'ın henüz ücretli Apple sertifikası yok, bu yüzden macOS ilk açılışta durdurur: **Bitti**'yi seç, sonra
  **Sistem Ayarları → Gizlilik ve Güvenlik → Yine de Aç**. macOS güncellemeden sonra yeniden sorabilir.
- Çizim, katmanlar, 3B nesneler, kolaj ve dosya biçimleri Windows'takiyle aynıdır; projeler iki sistem arasında taşınabilir.
- Yapay zekâ araçları, Windows'ta olduğu gibi modellerini ilk kullanımda indirir. Mac'inde çalışırlar, resimlerin hiçbir yere yüklenmez.
- Ayarlar: `~/Library/Application Support/Creaps/Painter`. Mac sürümü `Mac/` klasöründe (Avalonia, .NET 10); `Mac/package.sh` onu Mac'te paketler.

## Ayarlar nerede?

| Ne | Nerede |
|---|---|
| Ayarlar | `%APPDATA%\Creaps\Painter\settings.json` |
| Kurtarma dosyası, yapay zekâ modelleri, hata günlüğü | `%LOCALAPPDATA%\Creaps\Painter` |
| Klasör seçmeden kaydedilen projeler | `Belgeler\Painter Projeleri` |

İlk açılışta eski *Ressam*'ın ayarları (`%APPDATA%\Ressam`) varsa kopyalanır; eski klasöre dokunulmaz.

## Kaynaktan derleme

Gerekenler: .NET 10 SDK; kurulum dosyası için ayrıca [Creaps Installer](https://github.com/onuravci-github/CreapsInstaller)'ın `creaps-pack.exe` dosyası (bu reponun yanında `..\CreapsInstaller\Dist\creaps-pack.exe` olarak ya da yolu `CREAPS_PACK` ortam değişkeninde).

- `Build.cmd` — çift tıklayın: `App\Painter.exe` üretilir (Painter açıkken bile). Günlük: `build.log`.
- `Package.cmd` — çift tıklayın: `Dist\Painter-0.0.3-Setup.exe` (+ `.sha256`) üretilir. Günlük: `package.log`.

## Üçüncü parti bileşenler

SkiaSharp (MIT), ONNX Runtime (MIT), DirectML (Microsoft DirectML lisansı), .NET / WPF (MIT) ve yukarıdaki yapay zekâ modelleri.
Mac sürümü: .NET çalışma ortamı, Avalonia ve HarfBuzzSharp (MIT lisansı), yukarıdaki SkiaSharp ve ONNX Runtime ile Inter yazı tipi (SIL Open Font License 1.1).

## Lisans

Telif hakkı © 2026 Onur AVCI. Tüm hakları saklıdır. Bkz. [LICENSE](LICENSE). Kullanmak isterseniz lütfen izin isteyin.
