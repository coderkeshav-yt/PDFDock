# PDFDock (v1.0)

A clean, fast, modern Windows desktop PDF viewer and editor built with **C#**, **.NET 10 (LTS)**, and **WPF**.

## Features (v1.0 MVP)

- **File Operations**
  - Open PDFs via file dialog (`Ctrl+O`), drag & drop anywhere onto the window, or command-line argument.
  - Safe **Save** (`Ctrl+S`) and **Save As** (`Ctrl+Shift+S`) using temp-file-first writes and atomic replacement so original files are never corrupted or locked.
- **PDF Viewer**
  - High-DPI page rendering via Google PDFium (`PDFtoImage` `6.0.0`) into frozen WPF `BitmapSource`.
  - Bounded 12-page LRU cache and background neighbor prefetching for smooth navigation on large PDFs.
  - Zoom In (`Ctrl++`), Zoom Out (`Ctrl+-`), Reset (`Ctrl+0`), Fit to Width, and `Ctrl + Mouse Wheel` zoom.
  - Page navigation (Previous/Next buttons, `PageUp`/`PageDown`, and jump-to-page input).
- **Thumbnail Sidebar**
  - Virtualized left sidebar with lazy-loaded page thumbnails; click any thumbnail to jump directly to that page.
- **Page Editing (`PDFsharp` `6.2.4`)**
  - Rotate current page 90° Left or 90° Right.
  - Delete current page (with confirmation; prevents deleting the last remaining page).
  - Append / Merge another PDF into the open document.
  - Unsaved changes tracking (`*` in window title) with Save / Discard / Cancel prompt on close.
- **Windows 11 Light & Dark Themes**
  - Automatically matches Windows theme on startup with a live toolbar toggle.

## Tech Stack

- **Framework:** .NET 10 (`net10.0-windows`, WPF, Windows x64)
- **MVVM:** `CommunityToolkit.Mvvm` (`8.4.2`)
- **Rendering:** `PDFtoImage` (`6.0.0`)
- **PDF Editing:** `PDFsharp` (`6.2.4` — pinned below `6.5.0` to remain under MIT licensing)

## Build & Run

```powershell
dotnet restore
dotnet run
```

## Publish Single-File Standalone Executable

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -p:DebugSymbols=false
```

The standalone executable is generated at:
`bin/Release/net10.0-windows/win-x64/publish/PDFDock.exe`
