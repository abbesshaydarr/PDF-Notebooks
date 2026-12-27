# PDF-Notebooks

<p align="center">
  <img src="PDF-Notebooks/Assets/logo.png" width="160" alt="PDF-Notebooks logo" />
</p>

<p align="center">
  A Windows desktop app that organizes PDFs into <strong>Notebooks → Sections → PDFs</strong> and reads them in a built-in viewer.
</p>

Built with **WinUI 3**, **.NET 10**, and the **Windows App SDK**. Packaged as a signed **x64 MSIX**.

---

## Overview

PDF-Notebooks keeps all your PDFs in one place and lets you group them the way you think: notebooks, sections inside each notebook, and PDFs inside each section.

- PDFs are **copied** into the app's own storage on import as a `.notebox` package, so the library does not depend on the original files.
- Sections are **logical groups**, not folders. The whole hierarchy lives in one JSON index.
- The viewer uses the built-in `Windows.Data.Pdf` API. No external PDF engine is needed.

---

## Features

| Area | What you can do |
| --- | --- |
| **Notebooks** | Create, rename, recolor, and delete notebooks. |
| **Sections** | Create, rename, change the icon, and delete sections inside a notebook. |
| **PDFs** | Import one or more PDFs, rename and delete them, and read them in the viewer. |
| **Drag and drop** | Move a PDF to another section, move a section to another notebook, or drop `.pdf` files from Explorer onto a section. |
| **Search** | Click the search button in the sections header (or press Ctrl+F) to open the search panel. Search across all notebook names, section names, PDF titles, file names, notes, and the full text of PDF pages. Filter results by notebook, section, or search scope. Click a result to open the matching page. |
| **Viewer** | Continuous page scrolling, page navigation, zoom (50%–250%), fit page to width, and a notes pane per PDF. Zoom with the slider, Ctrl+mouse wheel, or a two-finger pinch on a touchpad. Pages render again at each zoom level, so they stay sharp. |
| **Pages** | Move a page up or down to swap its place, and edit its width and height in points. Page edits are saved in the `.notebox` file. |
| **Annotations** | Draw smooth freehand ink on any page. Add as many pencils as you want, each with a color and a size you pick. Change the size of the active pencil with the size slider. Right-click (or press-and-hold) a pencil to edit it: change its color and size, or delete it. Erase strokes with the eraser. The tools sit in a floating toolbar at the bottom of the viewer; the **Ink** button in the top toolbar shows or hides it. Strokes and pencils are saved. Undo and redo ink changes with the toolbar buttons or Ctrl+Z / Ctrl+Y. |
| **Resume** | Reopen each PDF on the last page you viewed. |
| **Layouts** | Floating auto-grow list cards or standard docked sidebars. |
| **Appearance** | Dark, Light, or follow the Windows theme. |
| **Settings** | Default zoom, file size display, remember last page, storage folder shortcut, reset to defaults. |
| **Backup & restore** | The app makes automatic backups of your library, notes, ink, and PDFs on startup and every 10 minutes after changes. In Settings you can save a backup file anywhere and restore from a backup file or the latest automatic backup. |

---

## Architecture

### Layer responsibilities

| Layer | Responsibility |
| --- | --- |
| **Views** | XAML UI, event handlers, drag and drop, viewer, dialogs. |
| **Models** | `Notebook`, `Section`, `PdfItem`, and `AppSettings`. Observable classes for XAML bindings. |
| **Services** | `LibraryService` is the single source of truth for the in-memory tree. `StorageService` owns all file I/O. `SettingsService` owns preferences. |
| **Converters** | Value converters for brushes, counters, file sizes, and visibility. |

---

## Project structure

```text
PDF-Notebooks.sln
│
├─ LICENSE                              MIT License
│
├─ PDF-Notebooks/                        WinUI 3 app project
│  ├─ Assets/app.ico                    App and window icon
│  ├─ Models/
│  │  ├─ LibraryModels.cs               Notebook, Section, PdfItem
│  │  ├─ NoteboxModels.cs               .notebox manifest, canvas, page metadata
│  │  ├─ PencilPreset.cs                Saved pencil color and size
│  │  ├─ InkModels.cs                   Ink strokes, undo actions, ink surface
│  │  └─ AppSettings.cs                 User preferences
│  ├─ Services/
│  │  ├─ LibraryService.cs              CRUD over the library, saves after each change
│  │  ├─ StorageService.cs              PDF copy, ink files, library.json load/save
│  │  ├─ NoteboxService.cs              .notebox package read/write
│  │  ├─ PdfSearchService.cs            Full-text PDF extraction and disk cache
│  │  ├─ PdfExportService.cs            Annotated PDF writer
│  │  ├─ SearchHelpers.cs               Query matching, snippets, page-map helpers
│  │  ├─ BackupService.cs               Zip backup and restore
│  │  └─ SettingsService.cs             settings.json load/save
│  ├─ Converters/Converters.cs          XAML value converters
│  ├─ Views/
│  │  ├─ MainWindow.xaml(.cs)           Three-pane UI and main features
│  │  ├─ PdfViewerControl.xaml(.cs)     PDF page renderer and notes pane
│  │  ├─ InkGeometry.cs                 Stroke smoothing, hit-testing, path helpers
│  │  ├─ SettingsPage.xaml(.cs)         Settings UI
│  │  ├─ RenameDialog.xaml(.cs)         Shared create/rename dialog
│  │  └─ SidebarSplitter.cs             Sidebar resize handle
│  ├─ App.xaml(.cs)                     App startup and resources
│  ├─ app.manifest                      DPI awareness and execution level
│  └─ PDF-Notebooks.csproj
│
└─ PDF-Notebooks.Package/                MSIX packaging project
   ├─ Package.appxmanifest              Identity, tiles, capabilities
   ├─ PDF-Notebooks.Package.wapproj      Packaging configuration and signing
   └─ Images/                           Tile, splash, and store logos
```

---

## Data storage

All data lives in an `AppData` folder. An unpackaged run keeps it next to the executable. An installed MSIX package keeps it in the package's local data folder: `%LOCALAPPDATA%\Packages\<Package>\LocalState\AppData` (the install folder is read-only).

```text
PDF-Notebooks.exe
AppData/
├─ library.json          Notebook, section, and PDF index
├─ settings.json         User preferences
├─ Pdfs/
│  ├─ 3f2a91....notebox   Imported PDF package, named by GUID
│  └─ 9b10cc....notebox
├─ SearchIndex/          Cached page text for full-text search (one JSON per PDF)
├─ Backups/
│  └─ auto-YYYYMMDD-HHMMSS.zip   Automatic backups (newest 10 kept)
├─ library.json.bak      Previous good copy of library.json
└─ library.json.corrupt-YYYYMMDDHHMMSS.bak   Created only if library.json is unreadable
```

- **Copy, never link.** On import, the PDF bytes are stored in `Pdfs/<guid>.notebox`. After that, the original path is not stored or used again. Moving or deleting the original file does not affect your library.
- **`.notebox` packages.** A `.notebox` file is a zip file with the original PDF (`document.pdf`) and a manifest (`manifest.json`). The manifest stores page order, per-page size overrides, and canvas positions (for a future infinite canvas). The source PDF never changes. Older entries that point to a bare `.pdf` file are converted to `.notebox` the first time they open.
- **Sections are virtual.** No folder is created for a section. The hierarchy exists only in `library.json`.
- **Flat storage.** Every PDF from every notebook lives in the single `Pdfs` folder.
- **Ink annotations.** Pencil strokes are saved per PDF in the `Ink` folder, one JSON file per PDF entry. Your pencils (color and size) are saved in `Ink\pencils.json`.
- **Safe saves.** `library.json`, `settings.json`, ink files, and pencils are written to a `.tmp` file first and then replace the real file. A crash during save cannot corrupt the saved data.
- **Backups.** A backup zip holds `library.json`, `settings.json`, all PDF packages, and all ink files. The app makes one automatically on startup and every 10 minutes after data changes, and keeps the newest 10 in `Backups`. In Settings, **Back up now** saves a backup file anywhere, and **Restore** replaces the current data from a backup. A safety backup of the current data is made before a restore.
- **Corrupt index recovery.** If `library.json` cannot be parsed, the app keeps a timestamped copy and falls back to `library.json.bak`. If that is also unreadable, it starts with an empty library.
- **Delete removes files.** Deleting a PDF, section, or notebook also deletes the matching copied PDF files from `Pdfs`.

---

## Tech stack

| Component | Choice |
| --- | --- |
| Language | C# (.NET 10) |
| UI framework | WinUI 3 (Windows App SDK 2.7.2) |
| Architecture pattern | MVVM helpers from CommunityToolkit.Mvvm |
| PDF rendering | `Windows.Data.Pdf` |
| Persistence | System.Text.Json |
| Target OS | Windows 10 1809 (build 17763) or later |
| Packages | `PDF-Notebooks.Package` (x64 MSIX, uses the Windows App Runtime 1.5 framework package) |

---

## Getting started

### Prerequisites

- Windows 10 version 1809 or later
- Visual Studio with:
  - **.NET Desktop Development** workload
  - **Windows application development** workload
  - **.NET 10 SDK**
- Windows App SDK 2.7.2 runtime (bundled for unpackaged runs; MSIX uses the framework package)

### Build and run the app

```powershell
cd PDF-Notebooks
dotnet build -p:Platform=x64
dotnet run -p:Platform=x64
```

The first launch creates `AppData` next to the built executable (or in the package's `LocalState\AppData` folder for an installed MSIX) and adds one starter notebook.

---


## Drag and drop reference

| Drag this | Drop on | Result |
| --- | --- | --- |
| PDF row | Section header | PDF moves to that section. The stored file stays on disk. |
| PDF row | Notebook in the notebook list | PDF moves to the first section of that notebook. A section named **General** is created if the notebook has none. |
| Section header | Notebook in the notebook list | Section moves to that notebook with all its PDFs. |
| `.pdf` files from Explorer | Section header | Files are copied into storage and added to that section. |

---

## Keyboard and viewer controls

| Control | Action |
| --- | --- |
| Toolbar page buttons | Go to the previous or next page |
| Page box | Type a page number and press Enter |
| Zoom slider | Change zoom from 50% to 250% |
| Fit button | Fit the page to the viewer width |
| Lists toggle | Show or hide the floating notebook and section cards |
| Notes button | Open or close the notes pane |
| Notes box | Type notes for the current PDF; notes save automatically |
| Right-click a pencil | Edit the pencil's color and size, or delete it |
| Ctrl+F | Open the search panel and focus the search box. Press Esc in the search box to close it. |
| Ctrl+B | Show or hide the notebook and section lists |
| Ctrl+E | Export the open PDF with ink annotations |
| Ctrl+S | Save the library and make a backup copy |
| Ctrl+= / Ctrl+- / Ctrl+0 | Zoom in, zoom out, or reset to 100% |
| Undo / Redo buttons, or Ctrl+Z / Ctrl+Y | Undo or redo ink strokes and erasing |
| Settings button | Open the settings page |

---

## Limitations and ideas

- The library is local to each Windows user and machine. There is no cloud sync.
- Search reads the text layer inside PDF pages. Scanned image-only PDFs have no text layer, so their pages are not searchable.
- PDF text selection is not supported. Ink strokes are freehand only: no text highlighting and no typed text on the page. Notes are plain text per PDF.
- A release build uses a self-signed test certificate. For broad public distribution without a certificate step, use a trusted code-signing certificate.
- Possible next features: per-section colors.

---

## License

This project is licensed under the MIT License. See the [LICENSE](LICENSE) file for details.
