<div align="center">

# BlueBee

**Effortless Bluetooth file transfers between your phone and Windows PC — *Share files. Instantly!***

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%2011%20(64--bit)-1D63ED?style=for-the-badge)](https://github.com/grandmeysam69/BlueBee/releases/latest)
[![.NET](https://img.shields.io/badge/.NET-10%20WPF-0EA5E9?style=for-the-badge)](https://dotnet.microsoft.com/)
[![Version](https://img.shields.io/badge/Version-v1.0.0-10B981?style=for-the-badge)](https://github.com/grandmeysam69/BlueBee/releases/latest)

[Download Installer](https://github.com/grandmeysam69/BlueBee/releases/latest) · [Features](#features) · [Build from Source](#build-from-source)

</div>

---

## Screenshots

<table>
  <tr>
    <td width="50%" align="center">
      <img src="docs/screenshots/bluebee-transfers.png" alt="BlueBee main window and transfer history" />
      <br /><sub><b>Main Window &amp; Transfer History</b></sub>
    </td>
    <td width="50%" align="center">
      <img src="docs/screenshots/bluebee-options.png" alt="BlueBee options drawer" />
      <br /><sub><b>Options &amp; Settings Drawer</b></sub>
    </td>
  </tr>
</table>

---

## Features

- **Receive Files Effortlessly (OBEX Server):** Listens for incoming Bluetooth OBEX transfers from phones and other devices, with live progress, speed readout, and optional **Auto-Accept** (or manual Accept/Decline prompt).
- **Send Files & Drag-and-Drop:** Click **Send File** or drop files directly onto the BlueBee window, pick any paired Bluetooth device, and monitor live transfer progress.
- **Instant File Actions:** Every completed transfer appears in the history list with one-click **Open File** and **Show in Explorer** buttons.
- **Custom Save Folder:** Saves received files to `Downloads\Bluetooth` by default, with a quick folder picker and opener.
- **Discoverable & Startup Controls:** Toggle Bluetooth discoverability when pairing new phones, enable **Start with Windows**, and inspect diagnostic logs anytime.
- **Zero-Admin Installer:** Installs cleanly per-user in `%LOCALAPPDATA%\Programs\BlueBee` with no administrator privileges required.

---

## Installation (Windows 10 / 11 x64)

1. Download **`BlueBee_Setup.exe`** from [**Releases**](https://github.com/grandmeysam69/BlueBee/releases/latest).
2. Run the installer (per-user install, no Admin rights needed) and launch **BlueBee** from the Desktop or Start Menu.

> **Requirements:** Windows 10 (build 19041+) or Windows 11 (64-bit) with a Bluetooth adapter.

---

## Build from Source

```bash
git clone https://github.com/grandmeysam69/BlueBee.git
cd BlueBee
dotnet run --project Source/BlueBee.csproj
```

### Build Self-Contained EXE & Installer

```bash
dotnet publish Source/BlueBee.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o SelfContained
makensis Installer/BlueBee.nsi
```

The standalone installer is output to `Installer/BlueBee_Setup.exe`.

---

## Repository Structure

```text
BlueBee/
├── Source/
│   ├── Bluetooth/          # Win32/WinRT Bluetooth radio, OBEX client & server
│   ├── Models/             # Transfer item model & formatting
│   ├── Resources/          # Application icon
│   ├── App.xaml(.cs)       # WPF styles & application entry point
│   ├── MainWindow.xaml(.cs)# Frameless UI, drag-and-drop, drawer & transfer flow
│   ├── AppSettings.cs      # Persistent user settings (%LOCALAPPDATA%\BlueDrop)
│   └── InstallReporter.cs  # One-time anonymous first-run install counter
├── Installer/
│   └── BlueBee.nsi         # NSIS Windows installer script
├── docs/screenshots/       # Application screenshots
└── README.md
```

---

## Privacy & Anonymous Install Count

- All Bluetooth transfers stay strictly local between your PC and paired devices.
- On **first launch only**, BlueBee sends a single anonymous request containing a randomly generated `install_id` (UUID), app version (`1.0.0`), and Windows version/architecture (`Windows 11 (x64)`), and marks `InstallReported = true` so it never sends again.

---

## Contact

- **GitHub:** [https://github.com/grandmeysam69](https://github.com/grandmeysam69)
- **Developer:** Meysam (`grandmeysam69@gmail.com`)
