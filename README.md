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

- PDFs are **copied** into the app's own storage on import, so the library does not depend on the original files.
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
| **Search** | Search across all notebook names, section names, PDF titles, file names, and notes. |
| **Viewer** | Continuous page scrolling, page navigation, zoom (50%–250%), fit page to width, and a notes pane per PDF. |
| **Resume** | Reopen each PDF on the last page you viewed. |
| **Layouts** | Floating auto-grow list cards or standard docked sidebars. |
| **Appearance** | Dark, Light, or follow the Windows theme. |
| **Settings** | Default zoom, file size display, remember last page, storage folder shortcut, reset to defaults. |

---

## Architecture

```mermaid
flowchart TB
    subgraph Presentation["Presentation (WinUI 3)"]
        MW[MainWindow<br/>Notebooks, Sections, PDFs, Search, Drag and drop]
        PV[PdfViewerControl<br/>Windows.Data.Pdf renderer, zoom, notes]
        SP[SettingsPage<br/>Preferences UI]
        RD[RenameDialog<br/>Create and rename dialog]
        CD[ContentDialog<br/>Delete confirmations]
    end

    subgraph Models["Models"]
        NB[Notebook]
        SE[Section]
        PI[PdfItem]
        AS[AppSettings]
    end

    subgraph Services["Services"]
        LS[LibraryService<br/>In-memory CRUD and save after each change]
        ST[StorageService<br/>File copy and JSON persistence]
        SS[SettingsService<br/>Load and save settings]
    end

    subgraph Converters["Converters"]
        CV[HexToBrush, PdfCount, FileSize, Visibility]
    end

    subgraph Storage["On-disk storage (AppData)"]
        LJ[(library.json)]
        SJ[(settings.json)]
        PF[(Pdfs/<guid>.pdf)]
    end

    MW --> LS
    MW --> PV
    MW --> SP
    MW --> RD
    MW --> CD
    MW --> Models
    PV --> PI
    SP --> AS
    SP --> SS
    LS --> ST
    LS --> Models
    SS --> SJ
    ST --> LJ
    ST --> PF
    MW --> Converters
```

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
├─ PDF-Notebooks/                        WinUI 3 app project
│  ├─ Assets/app.ico                    App and window icon
│  ├─ Models/
│  │  ├─ LibraryModels.cs               Notebook, Section, PdfItem
│  │  └─ AppSettings.cs                 User preferences
│  ├─ Services/
│  │  ├─ LibraryService.cs              CRUD over the library, saves after each change
│  │  ├─ StorageService.cs              PDF copy, library.json load/save
│  │  └─ SettingsService.cs             settings.json load/save
│  ├─ Converters/Converters.cs          XAML value converters
│  ├─ Views/
│  │  ├─ MainWindow.xaml(.cs)           Three-pane UI and main features
│  │  ├─ PdfViewerControl.xaml(.cs)     PDF page renderer and notes pane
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
│  ├─ 3f2a91....pdf      Imported PDF copy, named by GUID
│  └─ 9b10cc....pdf
└─ library.json.corrupt-YYYYMMDDHHMMSS.bak   Created only if library.json is unreadable
```

- **Copy, never link.** On import, the file bytes are copied to `Pdfs/<guid>.pdf`. After that, the original path is not stored or used again. Moving or deleting the original file does not affect your library.
- **Sections are virtual.** No folder is created for a section. The hierarchy exists only in `library.json`.
- **Flat storage.** Every PDF from every notebook lives in the single `Pdfs` folder.
- **Safe saves.** `library.json` and `settings.json` are written to a `.tmp` file first and then replace the real file. A crash during save cannot corrupt the index.
- **Corrupt index recovery.** If `library.json` cannot be parsed, the app keeps a timestamped backup copy and starts with an empty library.
- **Delete removes files.** Deleting a PDF, section, or notebook also deletes the matching copied PDF files from `Pdfs`.

---

## Tech stack

| Component | Choice |
| --- | --- |
| Language | C# (.NET 10) |
| UI framework | WinUI 3 (Windows App SDK 1.5) |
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
- Windows App SDK 1.5 runtime (included in the MSIX dependencies folder for sideloading)

### Build and run the app only

```powershell
cd PDF-Notebooks
dotnet build -p:Platform=x64
dotnet run -p:Platform=x64
```

The first launch creates `AppData` next to the built executable (or in the package's `LocalState\AppData` folder for an installed MSIX) and adds one starter notebook.

### Build the x64 MSIX

Open the solution in Visual Studio:

1. Open `PDF-Notebooks.sln`.
2. Set the configuration to **Release | x64**.
3. Select **PDF-Notebooks.Package** as the startup project.
4. Build the solution or use **Project → Publish → Create App Packages**.

Or build from Developer PowerShell:

```powershell
msbuild PDF-Notebooks.Package\PDF-Notebooks.Package.wapproj `
  -restore -p:Configuration=Release -p:Platform=x64
```

The packaging project is configured to generate an x64 MSIX on Release builds with these settings:

| Property | Value | Effect |
| --- | --- | --- |
| `GenerateAppxPackageOnBuild` | `true` | Creates the MSIX during build. |
| `AppxBundle` | `Never` | Produces one `.msix` file, not a bundle. |
| `UapAppxPackageBuildMode` | `SideloadOnly` | Includes install scripts and the test certificate. |

Output folder:

```text
PDF-Notebooks.Package/AppPackages/PDF-Notebooks.Package_1.0.0.0_x64_Test/
├─ PDF-Notebooks.Package_1.0.0.0_x64.msix
├─ PDF-Notebooks.Package_1.0.0.0_x64.cer
├─ Add-AppDevPackage.ps1
├─ Install.ps1
└─ Dependencies/x64/
   ├─ Microsoft.WindowsAppRuntime.1.5.msix
   └─ Microsoft.VCLibs.x64.14.00.Desktop.appx
```

---

## Install a release build

### Option A: Use the install script (easy)

1. Download `PDF-Notebooks.Package_1.0.0.0_x64.msix`, `PDF-Notebooks.Package_1.0.0.0_x64.cer`, and the `Dependencies` folder.
2. Keep them in the same folder layout.
3. Run `Add-AppDevPackage.ps1` in PowerShell. It installs the certificate, the dependencies, and the app.

### Option B: Install manually

```powershell
# 1. Trust the package certificate (current user)
Import-Certificate -FilePath .\PDF-Notebooks.Package_1.0.0.0_x64.cer `
  -CertStoreLocation Cert:\CurrentUser\TrustedPeople

# 2. Install the runtime dependencies
Add-AppxPackage .\Dependencies\x64\Microsoft.WindowsAppRuntime.1.5.msix
Add-AppxPackage .\Dependencies\x64\Microsoft.VCLibs.x64.14.00.Desktop.appx

# 3. Install the app
Add-AppxPackage .\PDF-Notebooks.Package_1.0.0.0_x64.msix
```

> **Important:** The MSIX is signed with a self-signed test certificate (`CN=abbas`). Windows will not install it until you trust the `.cer` file. Never share the private key file (`PDF-Notebooks.Package_TemporaryKey.pfx`).

To remove the app:

```powershell
Get-AppxPackage *0636563c-67f7-4eaa-a583-0e38f11d91c6* | Remove-AppxPackage
```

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
| Settings button | Open the settings page |

---

## Limitations and ideas

- The library is local to each Windows user and machine. There is no cloud sync.
- Search is a simple case-insensitive text match. It does not index the text inside PDF pages.
- PDF text selection, highlighting, and annotations are not supported. Notes are plain text per PDF.
- A release build uses a self-signed test certificate. For broad public distribution without a certificate step, use a trusted code-signing certificate.
- Possible next features: export and import of the library, per-section colors, and text search inside PDFs.

---

## License

No license file is included in this repository.
