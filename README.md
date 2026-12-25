# StepTrail

**Step-by-step guides from your mouse clicks.**
Start a recording, click through a workflow, stop – StepTrail turns every click into a numbered step with a screenshot and a ready-written instruction. Polish it in the built-in editor and export it as HTML, Word, PDF, Markdown or single images.

Free and open source (GPL-3.0) for Windows 10 and 11. Everything stays on your computer – no account, no cloud, no telemetry.

<!-- GitHub shows the dark screenshot to visitors who use GitHub in dark mode. -->
<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/screenshots/main-dark.png">
  <img alt="StepTrail with a recorded guide: step list on the left, the annotated screenshot in the middle, step text and notes on the right" src="docs/screenshots/main-light.png">
</picture>

## What it can do

### Record
- **Every click becomes a step** – with a screenshot of the monitor or just the clicked window, and a marker on the click point.
- **Written for you** – StepTrail recognizes buttons, menu items, tabs, fields and links via UI Automation and writes the step text: *Click the “Save” button in the “Editor” window.*
- **Keyboard input** – typed text between two clicks becomes its own step (*Type “Jane Doe” in the “Name” field and press Tab*).
- **Passwords stay private** – nothing typed into a password field is ever stored, only *enter the password*. If a field can't be checked safely, its content is left out too.
- **Global shortcuts** – start/stop with Ctrl+Shift+F9, pause with Ctrl+Shift+F10 (configurable). A small overlay shows the recording state and never appears in your screenshots.
- **Continue recording** – append more steps to a guide you already have.

### Edit
- Change step texts, add notes, reorder steps with drag and drop, merge or delete them.
- Annotate screenshots: **arrows, rectangles, text**, **pixelate** or **black out** sensitive areas, **crop** – or crop automatically around the click point.
- Everything is non-destructive and stored as data: the original screenshot is kept, and every change can be undone (Ctrl+Z / Ctrl+Y).

### Share
- **HTML** – one self-contained, printable file with embedded images
- **Word (.docx)** – real headings, so steps show up in the navigation pane and table of contents
- **PDF** – searchable text, a step is never split across pages
- **Markdown** – plus an image folder, ready for a Git repository or wiki
- **PNG or JPEG images** – one numbered image per step, ready to paste into tickets, chats or slides (PNG keeps text sharp, JPEG makes smaller files)
- **.stepguide** – a single file with the whole editable guide, to pass on to others

### Comfortable
- Light and dark mode, or follow the Windows setting ([light](docs/screenshots/main-light.png) · [dark](docs/screenshots/main-dark.png))
- Recent guides on the start page and under *Recent*
- Built-in updates from GitHub releases (can be turned off)
- Installs per user, **no administrator rights** needed

## Install

1. Download `StepTrail-Setup-x.y.z.exe` from the [latest release](https://github.com/alexanderopitz/StepTrail/releases/latest).
2. Run it. StepTrail is installed to `%LOCALAPPDATA%\Programs\StepTrail` – no admin rights, no separate .NET runtime needed.

Later versions are offered inside the app (*Settings → Updates*). Your recordings in `Documents\StepTrail` and your settings are kept when updating or uninstalling.

**Requirements:** Windows 10 (version 1809 or later) or Windows 11, 64-bit.

## Use

1. Click **Start recording** (or press Ctrl+Shift+F9).
2. Do the task you want to document. Every click becomes a step.
3. Press **Stop** (or Ctrl+Shift+F9 again). The guide opens in the editor.
4. Adjust texts and screenshots, then **Export**.

Tips: in the image editor, the tools have shortcuts (V select, A arrow, R rectangle, T text, P pixelate, B black out, C crop); arrow keys move the selected element (Shift = 10 px).

## Privacy

- Recordings are saved locally (`Documents\StepTrail` by default).
- StepTrail sends nothing anywhere. The only network request is the optional update check, which asks the public GitHub API for the latest release – without any information about you or your guides.
- The log (`%LOCALAPPDATA%\StepTrail\logs`) contains technical events, never typed text.

## Build from source

Requirements: [.NET 10 SDK](https://dotnet.microsoft.com/download) on Windows.

```powershell
git clone https://github.com/alexanderopitz/StepTrail.git
cd StepTrail
dotnet run --project StepTrail
```

To build the installer you also need [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`winget install JRSoftware.InnoSetup`):

```powershell
cd installer
.\build-installer.ps1            # creates installer\output\StepTrail-Setup-<version>.exe
.\build-installer.ps1 -Release   # also publishes it as a GitHub release (needs the GitHub CLI)
```

The built-in updater checks the GitHub releases of the repository set in `StepTrail/StepTrail.csproj` (`<AssemblyMetadata Include="UpdateRepository" …>`). If you publish your own fork, change it there; users can't change it in the app.

### Project layout

| Folder | Contents |
| --- | --- |
| `StepTrail/Services` | Recording pipeline (mouse/keyboard hooks, screenshots, UI Automation), storage, exporters, updater |
| `StepTrail/ViewModels` | MVVM view models (CommunityToolkit.Mvvm) |
| `StepTrail/Views` | WPF windows and the image editor surface |
| `StepTrail/Themes` | Light and dark color palettes |
| `installer` | Inno Setup script and build script |
| `StepTrail/Assets` | App icon (`StepTrail.ico`) and its SVG sources (icon and logo) |

## Contributing

Bug reports, ideas and pull requests are welcome – please open an [issue](https://github.com/alexanderopitz/StepTrail/issues) first for larger changes.

## How this was built

Most of the code was written with the help of AI assistants. I defined the features and the design, tested the result and reviewed parts of the code.

- **Tested by hand:** Windows 11
- **Automated tests:** none yet

StepTrail records clicks and keyboard input while a recording is running. Check your guide for sensitive data before you share it.

## License

Copyright © 2026 Alexander Opitz

StepTrail is free software: you can redistribute it and/or modify it under the terms of the [GNU General Public License](LICENSE) as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.

In short: you may use, study, share and change StepTrail – also commercially. If you distribute it or a modified version, you must do so under the same license, include the license text and make the complete source code available.

StepTrail is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the [GNU General Public License](LICENSE) for more details.

It uses CommunityToolkit.Mvvm, FlaUI, DocumentFormat.OpenXml and SkiaSharp (all MIT) and Skia (BSD-3-Clause); see [THIRD-PARTY-NOTICES.txt](StepTrail/THIRD-PARTY-NOTICES.txt).
