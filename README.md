# Panel

A fast, offline-first comic and manga reader. One window, built with C# / .NET 8 and Avalonia (cross-platform UI).

## Get a Windows installer from GitHub

1. Upload everything in this folder to a GitHub repository (including the `.github` folder).
2. Open **Actions → Build Windows installer**. It only runs when you press **Run workflow**.
3. When it finishes (about 5 minutes), download the **Panel-Setup** artifact and unzip it.
4. Run **`Panel-Setup-x.y.z.exe`**: a normal installer wizard with install folder, Start Menu and desktop
   shortcuts, optional `.cbz`/`.cbt` file association, and a proper uninstaller in *Settings → Apps*.
   On uninstall it asks whether to also delete your library data.

Windows may show a SmartScreen warning because the installer isn't code-signed: **More info → Run anyway**.

## Supported formats

CBZ/ZIP, CBT/TAR, PDF, EPUB (image-based), and single JPEG/PNG/GIF/BMP/WEBP files.
Panel looks at what a file really is, not just its extension, so a ZIP named `.cbr` opens fine, and a RAR named `.zip` gets a clear explanation.
RAR/7z (CBR/CB7) are intentionally not supported yet. Panel recognises them and tells you, instead of failing silently.
To add them later, move the extensions in `Formats.cs` and add a `PageSource`.

## How titles are chosen

1. A title you set yourself (open **Details** on a comic and type one; never altered)
2. An online lookup, if you turned it on in Settings (off by default)
3. `ComicInfo.xml` inside the file
4. The cleaned-up file name

Titles are tidied for display ("Overgeared (Team Argo) #228 – Chapter 228" shows as **Overgeared**, with "Chapter 228" on the line below). Turn this off in Settings.

## Selecting comics

Clicking a comic makes it the *active* card: it just shows its cover as the background. To select comics, tick the
checkbox in a card's corner (it appears on hover, and on every card once any is ticked). The bar at the bottom then
offers Select all, Mark read, Favorite and a More menu. Ctrl+A ticks everything in view; Esc unticks.

## Keyboard shortcuts (reader)

Press `?` in the reader for the full list. Highlights: arrows / A D turn pages, Space scrolls then turns,
M flips manga direction, 1/2/3 layout, F fullscreen, G go to page, B bookmark, Ctrl+wheel zoom.

## If Panel freezes or closes while reading

Open **Settings → Compatibility** and turn on *Software rendering*, then restart Panel. It draws with the CPU
instead of the graphics card. Crash details are written to `%LocalAppData%\Panel\logs`.

## Where your data lives

`%LocalAppData%\Panel` (database `panel.db`, thumbnails, crash logs). If a `panel.db` file sits next to `Panel.exe`, Panel runs in portable mode and keeps everything there.

## Project layout

- `src/Panel.Core` – models, SQLite, scanning, archive/PDF/EPUB readers, image decoding. No UI code.
- `src/Panel.Desktop` – the Avalonia app (views, view-models, page surface).
- `tests/Panel.Tests` – unit tests for the core.

## Not built yet

Virtual shelves and series grouping, drag-cards-onto-shelf, marquee (rubber-band) selection, touch pinch gestures,
RAR/7z, auto-update, macOS/Linux packaging (the code is cross-platform; only the CI job is Windows-only for now).
