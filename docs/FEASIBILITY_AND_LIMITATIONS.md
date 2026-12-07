# Technical Feasibility and Restrictions (Windows 10 / 11)

This document answers the core engineering feasibility questions investigated on **Windows 11 (Build 26300)** with **Intel(R) Wireless Bluetooth(R)** and **Realtek(R) Audio** hardware prior to building the full application.

---

## 1. Investigation Answers

### Q1. Can Windows 10 and Windows 11 expose multiple independent Bluetooth headphone outputs simultaneously?
* **At the Windows Core Audio (`WASAPI`) layer:** Yes, each connected Bluetooth A2DP sink appears as an independent `IMMDevice` audio endpoint (`BTHENUM\...`).
* **At the Bluetooth radio & driver layer:** **Usually NO for 3 classic Bluetooth headphones on a single built-in laptop adapter.**
  * Most consumer laptop Bluetooth radios and Windows' Classic Bluetooth A2DP driver (`BthA2dp.sys` / Intel Smart Sound Technology for Bluetooth Audio) only sustain **1 active A2DP stereo stream** reliably (or up to 2 on specific dual-stream/Bluetooth LE Audio adapters when using LE Audio earbuds).
  * Ordinary headphones (e.g., boAt Rockerz, Airdopes, Sony WH-CH720N) use **Classic Bluetooth A2DP**, not Bluetooth LE Audio/Auracast. Connecting a second or third classic Bluetooth headphone to one laptop radio commonly disconnects, mutes, or stutters the earlier Bluetooth stream.

### Q2. Can the application route audio to multiple WASAPI output endpoints?
* **Yes.** Using WASAPI Shared Mode (`IAudioClient` + `IAudioRenderClient`), the application opens up to **3 independent render streams** simultaneously, each on its own thread with its own circular buffer, sample-rate converter, gain scaling, and error recovery.

### Q3. Can wired and Bluetooth outputs operate simultaneously?
* **Yes.** Wired/internal outputs (`Realtek(R) Audio`, USB DACs, 3.5mm jacks) and Bluetooth outputs (`BTHENUM`) use completely separate hardware paths and drivers, so **Wired + Bluetooth** (and **2 Wired/USB + 1 Bluetooth**) operate simultaneously without radio contention.

### Q4. What restrictions exist with Bluetooth adapters, drivers, and Windows audio endpoints?
1. **Single-Radio A2DP Limit:** A single built-in Bluetooth adapter normally cannot stream 3 separate classic A2DP audio connections simultaneously.
2. **A2DP vs. Hands-Free (`HFP` / `Headset`) Profile:** If a Bluetooth headphone's microphone is activated, Windows switches the device into low-quality mono **Hands-Free (`Headset`)** mode (8/16 kHz) and disables stereo A2DP (`Headphones`). Always select the **`Headphones (... Stereo)`** endpoint for music/video.
3. **Realtek Jack Sensing / Shared Codec Behavior:** On some laptops, plugging into the 3.5mm jack merges or disables the internal speaker unless the Realtek driver exposes `Headphone` and `Speaker` as separate independent WASAPI endpoints (on this test system, both `Headphone (Realtek(R) Audio)` and `Speaker (Realtek(R) Audio)` are exposed and initialize simultaneously).
4. **Windows Default Device Echo Risk:** Applications like browsers and media players already play directly to the Windows Default Output Device. Re-rendering captured loopback audio into that same Default Device would cause double-audio echo unless prevented.
   * **How this app solves it:** On Windows 10 Build 20348+ and Windows 11, the app uses **Process Loopback (`VAD\Process_Loopback` with `EXCLUDE_TARGET_PROCESS_TREE`)** so it never captures its own output, and treats the selected Windows Default Device as a **Direct Mirror Source** (controlling its volume/mute via `IAudioEndpointVolume` while rendering buffered streams to the other 1–2 selected outputs).

### Q5. How can independent output latency be measured and compensated?
* **Measurement:** Windows exposes `IAudioClient.GetStreamLatency` and `IAudioClient.GetDevicePeriod` for the OS mixer/buffer side (~10–40 ms). However, **Bluetooth A2DP wireless codec/radio transmission latency (~120–200 ms) is hidden inside the Bluetooth chip/headphone firmware** and is not reported accurately to WASAPI.
* **Compensation:** Each secondary output has an independent ring buffer and a live **Delay (`0–500 ms`)** adjustment. Users can delay a faster secondary output (such as a second wired/USB device or a lower-latency Bluetooth headphone) to align playback with a higher-latency Bluetooth headphone.
* **Honest limitation:** Because Windows media apps send audio directly to the Windows Default Device without passing through our buffer, artificial delay cannot be added to the active Windows Default Device itself without a virtual audio driver or rerouting default playback to an unused muted endpoint.

### Q6. Which audio-routing methods work without additional hardware?
* **WASAPI Process Loopback / Endpoint Loopback + Multi-Endpoint WASAPI Render** works completely in software with **zero extra drivers or virtual audio cables** for:
  * 1 Wired + 1 Bluetooth
  * 2 Wired/USB (where hardware provides separate outputs) + 1 Bluetooth
  * 2–3 Wired/USB/HDMI outputs

---

## 2. Responsibility Breakdown

| Feature | Supported Directly by Windows | Implemented by This Application | Requires Additional Hardware / Drivers |
| :--- | :---: | :---: | :---: |
| Bluetooth pairing & radio link management | Yes | UI trigger + `BluetoothApis` connect/disconnect | — |
| Exposing each active audio output as a WASAPI endpoint | Yes | Device discovery, classification & hot-plug tracking | — |
| System-wide audio capture excluding self (`Process_Loopback`) | Yes (Win10 20348+ / Win11) | Capture loop + Win10 legacy loopback fallback | — |
| Simultaneous routing to 2–3 WASAPI endpoints | — | Multi-threaded `OutputStreamWorker` fan-out | — |
| Sample-rate & channel conversion (`44.1 / 48 / 96 kHz`, mono/stereo) | — | Custom `AudioConverter` DSP pipeline | — |
| Master volume, individual volume, mute, pause/resume | — | Gain ramping + `IAudioEndpointVolume` mirror sync | — |
| Per-device buffer delay compensation (`0–500 ms`) | — | `FloatRingBuffer` prefill + drift clamping | — |
| Automatic survival if one headphone disconnects | — | Per-worker fault isolation | — |
| **3 simultaneous Classic Bluetooth A2DP headphones** | Adapter-limited (usually 1) | Supported if Windows exposes 2–3 active endpoints | **1–2 USB Bluetooth Audio Transmitters** (recommended) or Dual-Link BT adapter |
| **3 separate wired 3.5mm earphones on a laptop with 1 jack** | — | Supported if separate endpoints exist | **USB-C / USB Audio Dongles** or powered 3.5mm splitter |

---

## 3. Practical Solution When 3 Bluetooth Headphones Cannot Connect Simultaneously

If your laptop's internal Bluetooth adapter only allows **1 active Bluetooth headphone** at a time:
1. **Recommended Hybrid:** Connect **1 Bluetooth headphone** via the laptop's Bluetooth + **1–2 wired/USB earphones** via the 3.5mm jack / USB-C audio dongle.
2. **To run 2–3 Bluetooth headphones simultaneously:** Plug **1–2 USB Bluetooth Audio Transmitters** (adapters that register in Windows as `USB Audio` sound cards and pair directly to headphones 2 and 3). Windows sees them as independent wired USB endpoints, bypassing the laptop's internal Bluetooth radio limit completely.
