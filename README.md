# Panel

A fast, offline-first comic and manga reader. One window, built with C# / .NET 8 and Avalonia (cross-platform UI).

## Get a Windows installer from GitHub

1. Create a new GitHub repository and upload **everything in this folder** (including the hidden-looking `.github` folder).
2. Open the repo's **Actions** tab → **Build Windows installer** → **Run workflow**.
3. When the run finishes (about 5 minutes), open it and download the **Panel-Windows** artifact.
4. Unzip it and run **`PanelReader-win-Setup.exe`** to install. A portable zip is in there too.

To publish a proper release instead, push a tag such as `v1.0.0`. The workflow attaches the installer to a GitHub Release.

Windows may show a SmartScreen warning because the installer isn't code-signed. Choose **More info → Run anyway**.

## Supported formats

CBZ/ZIP, CBT/TAR, PDF, EPUB (image-based), and single JPEG/PNG/GIF/BMP/WEBP files.
RAR/7z (CBR/CB7) are intentionally not supported yet. Panel recognises them and tells you, instead of failing silently.
To add them later, move the extensions in `Formats.cs` and add a `PageSource`.

## How titles are chosen

1. A title you set yourself (open **Details** on a comic and type one)
2. An online lookup, if you turned it on in Settings (off by default)
3. `ComicInfo.xml` inside the file
4. The cleaned-up file name

## Keyboard shortcuts (reader)

Press `?` in the reader for the full list. Highlights: arrows / A D turn pages, Space scrolls then turns,
M flips manga direction, 1/2/3 layout, F fullscreen, G go to page, B bookmark, Ctrl+wheel zoom.

## Where your data lives

`%LocalAppData%\Panel` (database `panel.db`, thumbnails, crash logs). If a `panel.db` file sits next to `Panel.exe`, Panel runs in portable mode and keeps everything there.

## Project layout

- `src/Panel.Core` – models, SQLite, scanning, archive/PDF/EPUB readers, image decoding. No UI code.
- `src/Panel.Desktop` – the Avalonia app (views, view-models, page surface).
- `tests/Panel.Tests` – unit tests for the core.

## Not built yet

Virtual shelves and series grouping, drag-cards-onto-shelf, marquee (rubber-band) selection, touch pinch gestures,
RAR/7z, auto-update, macOS/Linux packaging (the code is cross-platform; only the CI job is Windows-only for now).
