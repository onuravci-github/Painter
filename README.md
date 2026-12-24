<p align="center"><img src="docs/painter-icon.png" width="128" alt="Painter icon"></p>

# Painter

**English** · [Türkçe](README.tr.md)

Painter is a fast, friendly image editor for Windows. Draw and paint with layers, edit photos, add text and shapes,
build collages, play with simple 3D objects — and use local AI to select objects with one click or remove a background.

![Painter](docs/painter-en.png)

![3D](docs/scene-en.png)

## Features

- **Painting:** round brush, soft airbrush, color blender, wet paint, watercolor, ink pen, marker, pencil, eraser; two colors (left / right mouse button), fill, color picker.
- **Layers:** add, reorder, hide, opacity, merge; drag pictures in as new layers; transparent canvas. Click any object to select its layer; every object has one clear frame: corners resize, edges widen, round buttons rotate it or stamp a copy. New shapes go onto the selected layer (or their own layer, if you prefer); 3D objects always stay objects.
- **Selection:** rectangle, ellipse, lasso, magic wand; move, flip, mirror, cut to a new layer.
- **Magic select (AI):** hover over an object and click — SAM 2.1 selects it with clean edges.
- **Remove background (AI):** one click; soft edges; undoable.
- **Text, shapes and vector drawings** that stay editable.
- **3D scene:** all 3D objects share one space with your canvas and float freely in it, with correct depth and light. They stay 3D objects in the project, so you can pick any of them again at any time. Press and drag to make one; click to choose it. Turn, move and zoom the camera; turn, tilt, widen and resize them with the buttons around their frame, move them nearer or farther, paint them right there; save the view as a picture.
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

## Painter on a Mac

- Download `Painter-<version>-Mac-arm64.dmg` (Apple Silicon: M1 and later) or `Painter-<version>-Mac-x64.dmg` (Intel) from the release page,
  open it and drag Painter to Applications. Needs macOS 14 or later.
- Painter has no paid Apple certificate yet, so macOS stops it the first time: choose **Done**, then
  **System Settings → Privacy & Security → Open Anyway**. macOS may ask again after an update.
- Drawing, layers, 3D objects, collage and file formats are the same as on Windows, and projects can be moved between the two.
- The AI tools download their models the first time you use them, as on Windows. They run on your Mac; pictures are not uploaded.
- Settings: `~/Library/Application Support/Creaps/Painter`. The Mac version is in `Mac/` (Avalonia, .NET 10); `Mac/package.sh` builds it on a Mac.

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
Mac version: the .NET runtime, Avalonia and HarfBuzzSharp (MIT licence), SkiaSharp and ONNX Runtime as above, and the font Inter (SIL Open Font License 1.1).

## License

Copyright © 2026 Onur AVCI. All rights reserved. See [LICENSE](LICENSE). If you would like to use this software, please ask for permission.
