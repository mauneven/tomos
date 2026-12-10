# Tomos

**Tomos** is a fast, lightweight, native open-source Windows 11 reader for **EPUB**, **PDF**, and **Manga / Comics (CBZ)**, crafted natively with **WinUI 3 (.NET 8)** and **Rust** (`tomos_core.dll`).

## Highlights
- **Native Windows 11 Design**: Authentic WinUI 3 Fluent interface with Mica, Mica Alt, Desktop Acrylic, extended title bar, and smooth layouts — zero Electron / WebView2 bloat.
- **3-in-1 Native Reading Engine**:
  - **EPUB 2 & 3**: Pure Rust ZIP/XML parser with full Table of Contents (`nav.xhtml` & `toc.ncx`), inline chapter images, full-text in-book search, click-to-highlight (4 colors) & personal notes, bookmarks, and crisp native typography.
  - **PDF**: Native Windows WinRT `Windows.Data.Pdf` HiDPI vector rendering, automatic cover thumbnails, Single Page & Two-Page Spread modes, smooth zoom (`Ctrl + Wheel`), and optional Warm Paper / Night Dim reading tints.
  - **Manga / CBZ**: Pure Rust archive reader with natural numeric page sorting, Single Page, Two-Page Spread, Vertical Webtoon Scroll, authentic Japanese **Right-to-Left (RTL)** reading direction, click-zone page turns, and background next-page preloading.
- **Personal Bookshelf**: Continue Reading hero card, drag-and-drop file/folder import, folder scanning, format filters, sorting, favorites, custom collections/shelves, and automatic reading progress tracking.
- **20 Languages**: Complete native localization across all 20 top Microsoft Store languages (including RTL Arabic).
- **Tomos Supporter** *(optional \$2.99 one-time Microsoft Store add-on)*: Unlocks curated Paper & OLED themes (*Warm Paper*, *Classic Sepia*, *Matcha Sage*, *Nordic Slate*, *OLED Pure Black*), editorial typography pack, justified alignment, custom RGB/Hex accent ColorPicker, and window materials.

## Building from Source
```powershell
# 1. Build & test Rust core
cd core
cargo test
cargo build --release

# 2. Build & test WinUI 3 app (zero warnings)
cd ..
dotnet build app/Tomos.csproj -c Release -p:Platform=x64 -p:TreatWarningsAsErrors=true
dotnet test tests/Tomos.Tests.csproj -c Release

# 3. Install locally with Start Menu shortcut
powershell -ExecutionPolicy Bypass -File scripts/install-local.ps1
```

## License
MIT License — Copyright (c) 2026 mauneven.
