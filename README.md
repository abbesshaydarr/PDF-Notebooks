# PDF Notebooks (WinUI 3)

A Windows desktop app that organizes PDFs into **Notebooks → Sections → PDFs**.

## How it meets your requirements

- **Notebooks**: top-level containers, create as many as you want (left column).
- **Sections**: a *purely logical* grouping inside a notebook — **not a folder**.
  Sections only exist as entries inside `AppData\library.json`. No folder is ever
  created for a section on disk.
- **PDFs are always copied, never linked/bound.** When you click the "+" on a
  section and pick a PDF, `StorageService.CopyPdfIntoStorageAsync` physically
  copies the file's bytes into `AppData\Pdfs\<guid>.pdf` inside the program's own
  folder. After that copy, the original file path is never stored or referenced
  again — deleting, moving, or renaming the original source file has zero effect
  on your library.
- **Everything lives in the program's folder**: the app writes to
  `<folder where the .exe runs from>\AppData\`:
  ```
  PdfNotebooks.exe
  AppData\
    library.json      <- all notebooks/sections/pdf metadata (the index)
    Pdfs\
      3f2a91....pdf    <- copied PDF files, flat, named by GUID
      9b10cc....pdf
  ```
  Sections and notebooks are reconstructed purely from `library.json` at startup —
  there is no notebook/section folder tree, only this one flat `Pdfs` folder plus
  the JSON index.
- **Organize**: rename/delete notebooks and sections via right-click context menus;
  drag a PDF row onto a different section header to move it there (copied file
  stays put on disk — only the JSON index entry moves, no extra copy is made).
- **View**: click any PDF to render it in the right-hand viewer (built on the
  built-in `Windows.Data.Pdf` API — no external PDF engine needed). Remembers last
  page viewed per PDF, has zoom and page navigation.

## Project layout

```
PdfNotebooks.sln
PdfNotebooks/
  PdfNotebooks.csproj
  app.manifest
  App.xaml / App.xaml.cs
  Models/LibraryModels.cs        <- Notebook, Section, PdfItem
  Services/StorageService.cs     <- file copying + JSON persistence (the "copy not bind" logic)
  Services/LibraryService.cs     <- in-memory CRUD over the library, saves after every change
  Converters/Converters.cs       <- XAML value converters
  Views/MainWindow.xaml(.cs)     <- 3-pane UI: Notebooks | Sections+PDFs | Viewer
  Views/PdfViewerControl.xaml(.cs) <- page renderer using Windows.Data.Pdf
  Views/RenameDialog.xaml(.cs)   <- shared rename/create dialog
```

## How to build (requires Windows)

This is a native WinUI 3 app and must be built on Windows — it can't be compiled
or run in this Linux container. Steps:

1. Install **Visual Studio 2022** (17.8+) with the **".NET Desktop Development"**
   and **"Windows App SDK C# Templates"** workloads (via Visual Studio Installer →
   enable "Windows application development").
2. Install the **.NET 8 SDK** if not already present.
3. Open `PdfNotebooks.sln` in Visual Studio.
4. Set the solution platform dropdown to **x64** (or arm64 on ARM devices).
5. Press **F5** (or Ctrl+F5) to build and run.

Alternatively from a Developer Command Prompt / PowerShell on Windows:

```powershell
cd PdfNotebooks
dotnet build -p:Platform=x64
dotnet run -p:Platform=x64 --project PdfNotebooks
```

The first run creates `AppData\` next to the built executable
(e.g. `PdfNotebooks\bin\x64\Debug\net8.0-windows10.0.19041.0\`) and seeds one
starter notebook.

## Notes / things you may want to tweak

- Drag-and-drop currently supports moving a **PDF between sections** within the
  same notebook view. Moving a whole **section between notebooks**, or a PDF
  across notebooks, is modeled in `LibraryService.MoveSectionAsync` /
  `MovePdfAsync` already — wiring that onto the Notebook list's drop handlers
  (`NotebookItem_DragOver` / `NotebookItem_Drop` in `MainWindow.xaml.cs`, currently
  stubbed) is a small follow-up if you want it.
- Section icons are a fixed Segoe Fluent glyph right now; swapping in a custom
  icon/color picker per section would be a natural next feature using the same
  pattern as the notebook color tags.
- `library.json` is written with an atomic temp-file-then-replace so a crash
  mid-save won't corrupt your index; if a corrupt file is ever detected on load,
  it's backed up with a timestamp instead of being silently discarded.
