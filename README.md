<p align="center">
  <img src="Assets/app-icon.png" width="128" height="128" alt="Had Island Icon" />
</p>

<h1 align="center">🏝️ Had Island</h1>

<p align="center">
  <strong>A native, physics-driven Dynamic Island for Windows 10 &amp; 11</strong><br/>
  Built with <strong>.NET 11</strong>, <strong>WPF</strong>, <strong>WinRT</strong>, and <strong>Win32 API</strong> ✨
</p>

<p align="center">
  <img src="https://img.shields.io/badge/.NET-11.0-512BD4?style=flat-square&logo=dotnet&logoColor=white" alt=".NET 11" />
  <img src="https://img.shields.io/badge/UI-WPF%20%2B%20Win32-0078D6?style=flat-square&logo=windows&logoColor=white" alt="WPF + Win32" />
  <img src="https://img.shields.io/badge/Platform-Windows%2010%2F11%20(x64)-00A4EF?style=flat-square&logo=windows11&logoColor=white" alt="Windows x64" />
  <img src="https://img.shields.io/badge/Theme-Classic%20%7C%20Liquid%20Glass-8B5CF6?style=flat-square" alt="Themes" />
</p>

---


<div align="center">
  <img src="https://github.com/White-Wolf-dv/White-Wolf-dv/blob/main/Gif/59.gif"  width="500" />
</div>


## 🌟 Overview

**Had Island** (`HadIsland.csproj`) is a lightweight desktop utility that brings a fluid, macOS-inspired Dynamic Island to the top center of your primary Windows display. It combines hardware-accelerated WPF rendering with low-level Win32 and WinRT APIs to deliver zero-focus-stealing interactions, real-time optical glass refraction, standalone media playback, Windows quick controls, live notifications, and a two-way file shelf.

---

## 🚀 Core Features

### 🌀 1. Apple-Grade Spring Physics & Concave Notch
* **Real Spring Interpolation (`Engine/SpringValue.cs`):** Under-damped spring physics modeled after SwiftUI/UIKit with `1/120s` sub-stepping for silky stability across 60Hz–144Hz+ displays.
* **Concave Bezel Silhouette (`Engine/NotchGeometryBuilder.cs`):** Dynamically generates the signature MacBook notch with concave top ears flowing seamlessly out of the top screen edge.
* **Zero Idle CPU Usage:** Automatically unhooks `CompositionTarget.Rendering` once all springs settle and the audio visualizer is idle. 🍃

### 🫧 2. Dual Themes — Classic Obsidian & Apple Liquid Glass
* **🖤 Classic Obsidian:** High-contrast matte dark surface with crisp ambient shadows.
* **💧 Apple Liquid Glass (`Services/BackdropBlurService.cs`):**
  * Captures the clean desktop behind the island using `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE)` + `DwmFlush` on a background thread (zero feedback loops, and screenshots stay completely intact).
  * Applies **Snell's Law** curved-bevel optical refraction, delicate RGB chromatic dispersion, dual-angle Fresnel specular rim lighting, and cursor-following sheen.
  * Automatically adapts contrast based on background luminance and respects Windows **Reduced Transparency** (`EnableTransparency`).

### 🎵 3. Standalone Local Music Player & System Media Sync
* **🎧 Independent Local Player (`Services/LocalPlayerService.cs`):** Built-in NAudio playback engine supporting `MP3`, `WAV`, `FLAC`, `M4A`, `AAC`, `WMA`, and `AIFF` with a pure-C# ID3v2 tag & embedded cover-art parser, persistent playlist, drag-and-drop queueing, and interactive seekbar.
* **📻 System Media Control (`Services/MediaService.cs`):** Connects to Windows GSMTC to detect and control active media sessions (Spotify, Chrome, Edge, YouTube, VLC, etc.) with real-time timeline extrapolation and dynamic album-art accent colors.
* **📊 Live Audio Visualizer (`Services/AudioVisualizerService.cs`):** 5-band perceptual frequency equalizer powered by WASAPI Loopback capture and a custom 256-point Radix-2 FFT.

### 🎛️ 4. Windows Control Center
* **📶 Connectivity & Toggles (`Services/QuickSettingsService.cs`):** Direct Wi-Fi and Bluetooth radio toggling via WinRT `Radio` API, Airplane Mode ✈️, Night Light 🌙 (instant warm tint + Windows settings), VPN detection 🛡️, and Mobile Hotspot 📡 (`NetworkOperatorTetheringManager`).
* **🖥️ Display & Accessibility:** Inline 4-mode Project switcher (`DisplaySwitch.exe`), Wired Display / Cast (`Win+K`), and quick launch for Magnifier 🔍, Live Captions 💬, and On-Screen Keyboard ⌨️.
* **🔊 Volume & Audio Routing (`Services/VolumeService.cs`, `Native/AudioPolicyConfig.cs`):** Master volume slider, mute toggle, live HUD, and inline playback device switching via `IPolicyConfig`.
* **☀️ 3-Tier Brightness Control (`Services/BrightnessService.cs`):** Supports laptop internal backlights (`\\.\LCD`), external DDC/CI monitors (`dxva2.dll`), and GDI Gamma Ramp fallback.

### 🔔 5. Live Windows Notifications
* **⚡ Auto-Activation (`Services/NotificationService.cs`):** Automatically enables `userNotificationListener` consent on startup and listens to Windows Toast notifications.
* **💬 Dynamic Banners & Alerts Center:** Incoming notifications pop into the island with app icons and spring animations, with full individual dismiss and clear-all support.

### 📂 6. Two-Way File Shelf & Focus Timer
* **📥 File Shelf (`Services/FileShelfService.cs`):** Drag any file or folder onto the notch to hold it with its native Windows shell icon (`SHGetFileInfo`), then drag individual items or all items straight out into any app.
* **⏱️ Focus Timer (Live Activity):** Wall-clock-accurate countdown timer (`100ms` UI refresh) with presets, live progress bar, compact notch readout, and completion HUD.

### 🎮 7. Gaming Mode & Non-Activating Window
* **🛡️ Non-Activating Overlay (`Native/Win32Interop.cs`):** Uses `WS_EX_NOACTIVATE`, `WS_EX_TOOLWINDOW`, and `WM_MOUSEACTIVATE` (`MA_NOACTIVATE`) so clicking the island never steals focus from games or apps, and keeps it hidden from `Alt+Tab` and the Taskbar.
* **🎯 Fullscreen Auto-Hide & Gaming Mode (`Ctrl+Alt+G`):** Automatically hides during fullscreen D3D/presentation apps (`SHQueryUserNotificationState`), or can be completely paused/disabled on demand with **0% background overhead**.

---

<div align="center">
  <img src="https://github.com/White-Wolf-dv/White-Wolf-dv/blob/main/Gif/55.gif"  width="500" />
</div>


## 🗂️ Project Architecture & Structure

```text
HadIsland/
├── 🎨 App.xaml                        # Global dark/glass styles, brushes, and control templates
├── 🚀 App.xaml.cs                     # Single-instance mutex (Global\HadIsland_SingleInstance_Mutex) & startup
├── 📦 HadIsland.csproj                # .NET 11 WPF project configuration (Win10 19041+ target, unsafe enabled)
├── 🖼️ MainWindow.xaml                 # Multi-layer island layout (Shadow, Glass Backdrop, Compact, HUD, Banner, Expanded)
├── 🧠 MainWindow.xaml.cs              # State machine, spring render loop, theme engine, and UI orchestration
├── 📜 app.manifest                    # Per-monitor DPI awareness & Windows compatibility manifest
│
├── 🖼️ Assets/
│   ├── app.ico                        # Multi-resolution application & system tray icon
│   └── app-icon.png                   # High-resolution squircle app icon
│
├── 🌀 Engine/
│   ├── NotchGeometryBuilder.cs        # Concave-ear Bezier PathGeometry generator & top specular arc
│   └── SpringValue.cs                 # Under-damped spring physics solver with sub-stepping
│
├── 🧩 Models/
│   ├── AppSettings.cs                 # User preferences schema (theme, hover, HUDs, startup, dimensions)
│   ├── MediaInfo.cs                   # Unified media state for Local Player & GSMTC
│   ├── NotchState.cs                  # Enums: NotchState, ExpandedTab, ControlSubPanel
│   ├── NotificationItem.cs            # Parsed Windows toast notification model
│   ├── QuickSettingsSnapshot.cs       # Control Center state snapshot & AudioOutputDeviceInfo
│   └── ShelfItem.cs                   # File Shelf entry model with shell icon & formatted size
│
├── 🔧 Native/
│   ├── AudioPolicyConfig.cs           # COM IPolicyConfig interop for switching default audio output
│   └── Win32Interop.cs                # P/Invoke declarations (User32, GDI32, Shell32, DWM, DXVA2, Kernel32)
│
└── ⚙️ Services/
    ├── AudioVisualizerService.cs      # WASAPI Loopback capture + 256-point Radix-2 FFT
    ├── BackdropBlurService.cs         # Zero-feedback DWM capture & unsafe Apple Liquid Glass optical shader
    ├── BrightnessService.cs           # 3-tier brightness controller (LCD IOCTL, DDC/CI, GDI Gamma)
    ├── FileShelfService.cs            # Persistent drag-and-drop file shelf with native shell icons
    ├── LocalPlayerService.cs          # Standalone NAudio player + pure-C# ID3v2/APIC metadata reader
    ├── MediaService.cs                # Windows GSMTC multi-session media controller
    ├── NotificationService.cs         # WinRT UserNotificationListener wrapper with auto-consent
    ├── PowerService.cs                # Battery percentage & AC charger plug/unplug monitor
    ├── QuickSettingsService.cs        # Wi-Fi, Bluetooth, Airplane, Night Light, VPN, Hotspot & Display service
    ├── SettingsService.cs             # JSON settings persistence & HKCU Run startup integration
    ├── TrayIconService.cs             # Pure Win32 System Tray icon, context menu & Ctrl+Alt+G hotkey
    └── VolumeService.cs               # NAudio CoreAudio master volume & endpoint enumeration
```

---

## ⚙️ Technical Highlights

| Component | Technology / API | Purpose |
| :--- | :--- | :--- |
| 🎯 **Target Framework** | `net11.0-windows10.0.19041.0` | Modern .NET 11 performance with full WinRT SDK projections |
| 🪟 **Window Behavior** | `WS_EX_NOACTIVATE` + `WS_EX_TOOLWINDOW` | Focus-safe floating overlay hidden from Taskbar & `Alt+Tab` |
| 🫧 **Optical Glass** | `WDA_EXCLUDEFROMCAPTURE` + `unsafe` BGRA | Real-time refracted Liquid Glass without DWM capture feedback |
| 🎵 **Audio Engine** | `NAudio` (`WaveOutEvent`, `WasapiLoopbackCapture`, `CoreAudioApi`) | Independent local playback, FFT visualizer, and master volume |
| 📌 **System Tray** | `Shell_NotifyIcon` (`user32.dll` / `shell32.dll`) | Pure Win32 tray icon & popup menu with zero WinForms overhead |

---

<div align="center">
  <img src="https://github.com/White-Wolf-dv/White-Wolf-dv/blob/main/Gif/63.gif"  width="500" />
</div>


## 💾 Data & Configuration Storage

All runtime user data is stored locally under `%LocalAppData%\HadIsland\`:

* ⚙️ `settings.json` — Persisted appearance (`UseLiquidGlass`), behavior, and HUD preferences.
* 🎶 `playlist.json` — Saved local audio file queue for the built-in music player.
* 📂 `shelf.json` — Persisted file paths currently held in the File Shelf.

---

## ⌨️ Shortcuts & Interactions

| Action / Shortcut | Behavior |
| :--- | :--- |
| 🖱️ **Hover / Click on Notch** | Expands the Dynamic Island with spring physics |
| 🔊 **Mouse Wheel on Notch** | Adjusts Windows master volume (`±4%`) |
| 🎮 **`Ctrl + Alt + G`** | Toggles **Gaming Mode** globally (disables/hides island with 0% overhead) |
| 🎵 **Drag Audio Files onto Notch** | Automatically queues and plays tracks in the Local Player |
| 📥 **Drag Any Files onto Shelf** | Stores files in the File Shelf for drag-out transfer |
| 🗑️ **Right-Click Shelf Item** | Removes the item from the File Shelf |
| 📂 **Double-Click Shelf Item** | Opens the file/folder with its default Windows application |
| ⏩ **Click Media Progress Bar** | Seeks directly to the selected timestamp |

---

## 🛠️ Build & Run

### 📋 Prerequisites
* 🪟 Windows 10 (build `19041` or later) or Windows 11 (`x64`)
* 🟣 **.NET 11 SDK or runtime**

### ▶️ Run in Release Mode
Run from inside the `HadIsland` project directory:
```bash
dotnet run -c Release
```

### 📦 Publish Single-File Executable

**🪶 Framework-dependent** *(lightweight — requires .NET 11 Desktop Runtime)*:
```bash
dotnet publish HadIsland.csproj -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```

**🚀 Self-contained** *(standalone `.exe` — runs on any Windows 10/11 PC without installing .NET)*:
```bash
dotnet publish HadIsland.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish
```
## 📄 License

This project is licensed under the **PolyForm Noncommercial License 1.0.0**, with additional attribution requirements.

- Free for personal and non-commercial use.
- Modification and redistribution are permitted for non-commercial purposes.
- Commercial use, sale, or monetization is prohibited without prior written permission from the original author.
- Proper credit to the original author must be preserved in any project using this software or any part of it.

**Original Author:** White-Wolf-dv

**Original Repository:** https://github.com/White-Wolf-dv/Had-Island

See the [LICENSE](./LICENSE) file for the complete license terms and additional attribution requirements.

© 2026 White-Wolf-dv. All rights reserved.
