<p align="center"><img src="docs/painter-icon.png" width="128" alt="Painter icon"></p>

# Painter

**English** · [Türkçe](#türkçe)

Painter is a fast, friendly image editor for Windows. Draw and paint with layers, edit photos, add text and shapes,
build collages, play with simple 3D objects — and use local AI to select objects with one click or remove a background.

![Painter](docs/painter-en.png)

## Features

- **Painting:** pencil, brush, marker, spray, eraser; two colors (left / right mouse button), fill, color picker.
- **Layers:** add, reorder, hide, opacity, merge; drag pictures in as new layers; transparent canvas. Click any object to select its layer; every object has resize and rotate handles. New shapes and 3D objects go onto the selected layer (or their own layer, if you prefer).
- **Selection:** rectangle, ellipse, lasso, magic wand; move, flip, mirror, cut to a new layer.
- **Magic select (AI):** hover over an object and click — SAM 2.1 selects it with clean edges.
- **Remove background (AI):** one click; soft edges; undoable.
- **Text, shapes and vector drawings** that stay editable.
- **3D objects:** add simple 3D shapes with real perspective and lighting; move, resize and rotate them with a gizmo, paint on them, move the light.
- **Collage:** ready-made layouts or a free size; drop photos into cells, then pan, zoom and rotate each one; any background color. Drawing stays inside the cells.
- **Canvas:** crop, resize, rotate, resample.
- **Batch resize from Explorer:** select pictures → right-click → *Resize with Painter* (percent or pixels, fit / fill / pad / stretch, format, quality).
- **Safe:** unlimited undo/redo, automatic recovery file, projects keep layers (`.painter`; older `.resim` projects still open). Nothing is overwritten silently: saving asks for a name and folder, and Quick save (Ctrl+E) always picks a new file name.
- **Notifications:** when a save, export, batch resize or AI model download finishes while Painter is in the background, a small notice with a thumbnail appears at the bottom-right. It never takes focus, stays quiet in fullscreen apps and Do Not Disturb, and can be turned off (settings menu → Notifications).
- **Themes, interface size, English / Turkish.**

| Remove background | Collage |
|---|---|
| ![Remove background](docs/remove-bg-en.png) | ![Collage](docs/collage-en.png) |

## System requirements

- Windows 10 or 11, 64-bit
- .NET 10 Desktop Runtime (the installer downloads it from Microsoft if it is missing)
- RAM measured on this version (Windows 11, 32 GB, RTX 4090):
  - **~150 MB** at idle, also with a 1600×1067 photo open
  - **~0.8 GB** while using Magic select, **up to ~1.9 GB** while removing a background (only one AI model is kept in memory at a time)
  - after 3 idle minutes the models are released again (~0.65 GB)
  - without a usable graphics card the AI runs on the processor: background removal briefly needs up to ~5 GB
- A DirectX 12 graphics card makes the AI tools faster and lighter (DirectML; Painter picks the card with the most video memory); without one they run on the processor.
- Disk: about 43 MB for the app (installer: 19 MB), plus 335 MB if you download both AI models.

## Installation

1. Download `Painter-0.0.3-Setup.exe` from the [Releases](../../releases) page and run it.
2. Painter is installed to `Program Files\Creaps\Painter` (Windows asks for administrator permission once).
3. The installer is not code-signed, so Windows SmartScreen may say *“Windows protected your PC”*.
   Click **More info → Run anyway**.

The setup can also add a desktop shortcut and lets you choose another folder ("Change"). It adds "Edit with Painter" and
"Resize with Painter" to the right-click menu of pictures. Uninstall from *Settings → Apps*: it removes the right-click entries,
and your settings and downloaded models only if you tick "Also delete my settings and data". Your pictures and projects are never deleted.

### Updates

Painter checks for a new version once a day (*settings menu → Updates → Check automatically*, on by default), or when you click
**Check for updates**. When one is ready, a small notice shows what's new with **Update**, **Later** and **Skip this version**.
Update closes Painter (unsaved work goes to the recovery file and is offered back), installs the new version and starts it again;
your settings, pictures and models are kept. The check only asks GitHub for the latest release; nothing about you or your pictures is sent.

## Optional components: AI models

The AI models are **not** included in the installer (they are large). The first time you use *Magic select* or *Remove background*,
Painter asks whether to download the model. Downloads are checked (size + SHA-256) and an interrupted download leaves nothing behind.
Everything runs on your computer; your pictures are never uploaded.

| Model | Used for | Size | License | Source |
|---|---|---|---|---|
| SAM 2.1 Hiera Tiny (Meta) — encoder + decoder, ONNX export by samexporter | Magic select | 104 MB + 16 MB | Apache-2.0 | [huggingface.co/nrl-ai/samexporter-onnx-models](https://huggingface.co/nrl-ai/samexporter-onnx-models/tree/5050a79cd4b912dd745fff83047c4ef6fbd97be5/sam2_1_hiera_tiny) · original: [facebookresearch/sam2](https://github.com/facebookresearch/sam2) |
| BiRefNet-lite (general, Swin-T backbone), ONNX export by rembg | Remove background | 214 MB | MIT | [github.com/danielgatis/rembg releases](https://github.com/danielgatis/rembg/releases/download/v0.0.0/BiRefNet-general-bb_swin_v1_tiny-epoch_232.onnx) · original: [ZhengPeng7/BiRefNet](https://github.com/ZhengPeng7/BiRefNet) |

Models are stored in `%LOCALAPPDATA%\Creaps\Painter\models`.

## Where settings are kept

| What | Where |
|---|---|
| Settings | `%APPDATA%\Creaps\Painter\settings.json` |
| Recovery file, AI models, error log | `%LOCALAPPDATA%\Creaps\Painter` |
| Projects saved without choosing a folder | `Documents\Painter Projects` |

On first start Painter copies the settings of its predecessor *Ressam* (`%APPDATA%\Ressam`), if present. The old folder is left untouched.

## Building from source

Requirements: .NET 10 SDK; for the installer also `creaps-pack.exe` from the [Creaps Installer](https://github.com/onuravci-github/CreapsInstaller) (next to this repo as `..\CreapsInstaller\Dist\creaps-pack.exe`, or set `CREAPS_PACK` to its path).

- `Build.cmd` — double-click: builds `App\Painter.exe` (works even while Painter is open). Log: `build.log`.
- `Package.cmd` — double-click: builds the release and `Dist\Painter-0.0.3-Setup.exe` (+ `.sha256`). Log: `package.log`.

Or by hand: `dotnet publish Painter.csproj -c Release -o App`.

## Third-party components

| Component | License |
|---|---|
| [SkiaSharp](https://github.com/mono/SkiaSharp) / Skia | MIT / BSD-3-Clause |
| [ONNX Runtime](https://github.com/microsoft/onnxruntime) (DirectML) | MIT |
| [DirectML](https://github.com/microsoft/DirectML) redistributable | Microsoft DirectML license |
| .NET / WPF | MIT |
| AI models | see the table above |

## License

Copyright © 2026 Onur AVCI. All rights reserved. See [LICENSE](LICENSE). If you would like to use this software, please ask for permission.

---

# Türkçe

Painter, Windows için hızlı ve kolay bir resim düzenleyicidir. Katmanlarla çizip boyayın, fotoğraf düzenleyin, yazı ve şekil ekleyin,
kolaj yapın, basit 3B nesnelerle oynayın — yerel yapay zekâyla tek tıkla nesne seçin ya da arka planı kaldırın.

![Painter](docs/painter-tr.png)

## Özellikler

- **Boyama:** kalem, fırça, işaret kalemi, sprey, silgi; iki renk (sol / sağ fare tuşu), kova, damlalık.
- **Katmanlar:** ekle, sırala, gizle, opaklık, birleştir; resimleri sürükleyip katman olarak ekle; saydam tuval. Bir nesneye tıklayınca katmanı seçilir; her nesnenin boyutlandırma ve döndürme tutamaçları var. Yeni şekiller ve 3B nesneler seçili katmana eklenir (istersen kendi katmanlarına).
- **Seçim:** dikdörtgen, elips, kement, sihirli değnek; taşı, çevir, aynala, yeni katmana kes.
- **Sihirli seçim (yapay zekâ):** fareyle nesnenin üstüne gel ve tıkla — SAM 2.1 temiz kenarlarla seçer.
- **Arka planı kaldır (yapay zekâ):** tek tık; yumuşak kenar; geri alınabilir.
- **Yazı, şekil ve vektör çizimler** sonradan da düzenlenebilir.
- **3B nesneler:** gerçek perspektif ve ışıkla basit 3B şekiller ekle; tutamaçlarla taşı, boyutlandır, döndür, üstüne boya, ışığı oynat.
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

## Lisans

Telif hakkı © 2026 Onur AVCI. Tüm hakları saklıdır. Bkz. [LICENSE](LICENSE). Kullanmak isterseniz lütfen izin isteyin.
