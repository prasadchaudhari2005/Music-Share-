# Universal Audio Share (Windows 10 / 11)

Stream Windows audio simultaneously to **up to 3 wired and Bluetooth headphones or speakers** using native Windows **WASAPI** and **Core Audio APIs**—requiring **no virtual audio drivers, external SDKs, or installation**.

---

## Features

* **Multi-Device Simultaneous Playback (Up to 3 Outputs):** Route system audio to any combination of wired (`3.5 mm`, `USB DAC`, `Speakers`), digital (`HDMI`/`DisplayPort`), and Bluetooth (`Headphones`) devices supported by your hardware.
* **Standalone Single Executable:** Compiled with an embedded icon into `dist/UniversalAudioShare.exe` (~795 KB) on `.NET Framework 4.8` (built into Windows 10/11)—share and run the `.exe` directly with no installer or extra files.
* **Safe Volume Controls (Without Changing Windows' Volume Bar):**
  * **20% Safe Startup Volume:** Devices start at `20%` in-app by default when opened.
  * **Master Volume (`0–100%`)** and per-device **Volume (`0–150%`, with soft-limited loudness boost above `100%`)** scaled purely in software on routed outputs so Windows' default volume bar stays untouched.
  * Per-device **Mute / Unmute** and **Bass Boost (`Default` to `More Bass`, up to `+12 dB`)** on routed secondary outputs.
* **Sync & Playback Management:**
  * Per-device **Sync Delay (`0–500 ms` in `10 ms` steps)** plus live latency estimate (`LatencyDisplay`).
  * **Start Sharing / Stop Sharing / Pause / Resume** and **Scan / Refresh** with hot-plug tracking.
  * Built-in Bluetooth **Connect / Disconnect** and quick shortcut to **Windows Bluetooth Settings**.
  * **Auto-Disconnect Recovery:** If one output disconnects mid-session, remaining active devices continue playing uninterrupted.
  * **Light / Dark Mode** theme toggle.
* **Custom WASAPI Audio Engine:**
  * Windows 10/11 **Process Loopback (`VAD\Process_Loopback`)** excluding self to prevent feedback loops (with automatic standard WASAPI endpoint loopback fallback).
  * Independent per-device render threads with circular ring buffers (`FloatRingBuffer`), sample-rate/channel conversion (`AudioConverter`), and bass shelf DSP (`BassBoostFilter`).

---

## Requirements

* **OS:** Windows 10 (64-bit) or Windows 11 (64-bit) *(Win11 / Win10 Build 20348+ uses Process Loopback; older builds fall back to standard WASAPI endpoint loopback)*
* **Runtime:** `.NET Framework 4.8` *(pre-installed on Windows 10/11)*

---

## Setup

### Option 1: Run Directly (No Setup Required)
1. Download or copy `dist/UniversalAudioShare.exe` anywhere on your PC.
2. Double-click **`UniversalAudioShare.exe`** to launch—no installation or extra files are required.

### Option 2: Build & Test From Source
Requires only the built-in `.NET Framework 4.8` `MSBuild.exe` and `csc.exe` (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319`):

```powershell
# Build Release executable into dist\UniversalAudioShare.exe
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Build and run automated unit + live WASAPI integration tests
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunTests
```

---

## How to Use

1. **Connect your audio devices:**
   * Plug in wired headphones/speakers or pair your Bluetooth headphones in **Windows Settings → Bluetooth & devices** (you can click **Bluetooth Settings** in the top-right of the app, or **Connect** on a paired Bluetooth device in the list).
2. **Select 2 or 3 outputs:**
   * Open **Universal Audio Share** and check up to **3** connected devices (clicking **Scan / Refresh** updates the list anytime).
3. **Start sharing:**
   * Click **Start Sharing** and play audio from any app (browser, media player, etc.).
   * Use **Pause / Resume** or **Stop Sharing** at any time.
4. **Adjust volume, bass, and sync:**
   * **Master Volume** scales all routed outputs together; each device's **Volume (`0–150%`)**, **Mute**, **Delay (`-10` / `+10 ms`)**, and **Bass** adjust that device individually.
   * **Syncing Wired + Bluetooth (eliminating echo):** Classic Bluetooth A2DP wireless hardware has ~120–200 ms of radio/codec latency compared to wired audio, and the current Windows **Default** playback device plays directly from Windows without passing through the app's buffer. To align Wired and Bluetooth in sync (and unlock the Wired device's in-app volume, bass, and delay controls):
     1. In the Windows taskbar (**Speaker icon → `>`**), set your **Bluetooth headphones** as the Windows **Default** output device.
     2. Click **Scan / Refresh** in Universal Audio Share so the blue **`Default`** badge moves onto your Bluetooth device.
     3. Check both devices, click **Start Sharing**, and tap **`+10`** on the **Wired** device's **Delay** (typically around `70–150 ms`) until both play in sync.

---

## Project Structure

```text
UniversalAudioShare/
├── build.ps1                          # Release build script & EngineTests runner
├── UniversalAudioShare.sln
├── dist/
│   └── UniversalAudioShare.exe        # Standalone executable (with embedded icon)
├── docs/
│   ├── FEASIBILITY_AND_LIMITATIONS.md # Windows/Bluetooth technical limits & solutions
│   ├── TESTING_GUIDE.md               # Automated verification & physical test checklist
│   └── TROUBLESHOOTING.md             # Common Bluetooth, A2DP/HFP & sync fixes
├── src/UniversalAudioShare/
│   ├── Assets/                        # App icon & visual assets
│   ├── Engine/                        # Capture, resampling, ring buffers, bass DSP & workers
│   ├── Interop/                       # Core Audio WASAPI & BluetoothApis.dll COM/PInvoke
│   ├── Models/                        # AudioDeviceInfo view model
│   ├── Themes/                        # Light & Dark mode brushes
│   └── MainWindow.xaml(.cs)           # WPF desktop UI
└── tests/
    └── EngineTests.cs                 # Unit & live WASAPI integration tests
```

---

## Additional Documentation

* [Technical Feasibility & Bluetooth Limitations](docs/FEASIBILITY_AND_LIMITATIONS.md)
* [Testing & Verification Guide](docs/TESTING_GUIDE.md)
* [Troubleshooting Guide](docs/TROUBLESHOOTING.md)
