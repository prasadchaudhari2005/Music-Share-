# Testing & Verification Guide

## 1. Automated Engine & Live Windows WASAPI Verification (Completed)

Run the automated test suite with zero extra setup:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -RunTests
```

### Verified Results (`19 passed, 0 failed`)
Tested on **Windows 11 (Build 26300)** with active hardware endpoints `Headphone (Realtek(R) Audio)` and `Speaker (Realtek(R) Audio)`:
* `FloatRingBuffer`: delay prefill frames, read/write continuity, soft drift clamping on clock skew.
* `AudioConverter`: `48 kHz -> 44.1 kHz` resampling accuracy, NaN/clipping bounds, `Pcm16` mono downmix encoding.
* 3-output fan-out DSP: simultaneous conversion & independent buffering at `44.1 kHz`, `48 kHz`, and `96 kHz`.
* Max-3 selection enforcement (`AudioSharingEngine.Start` rejects 4 selected outputs).
* Live Windows Core Audio endpoint enumeration (detecting Wired `INTELAUDIO` and paired Bluetooth `BTHENUM` endpoints).
* Live `Process_Loopback` (`EXCLUDE_TARGET_PROCESS_TREE`) capture + simultaneous multi-endpoint WASAPI shared-mode rendering (`TotalFramesRendered > 0`).
* Live `Pause()`, `Resume()`, `MasterVolume`, individual `Volume`, `DelayMs` adjustment, and clean `Stop()` endpoint state restoration.

---

## 2. Physical Device Test Matrix (User Hardware Checklist)

Because physical Bluetooth headphones (`boAt Rockerz 518`, `WH-CH720N`, `Airdopes 161`, etc.) were disconnected during build verification, run these manual checks on your laptop with actual headphones attached:

| # | Combination | Steps & What to Verify | Status |
| :--- | :--- | :--- | :--- |
| 1 | **Wired + Wired** (`Headphone` + `Speaker` / USB DAC) | Select both, start sharing, play music/video. Verify both play cleanly with no echo. | Live WASAPI engine verified; confirm audio by ear |
| 2 | **Wired + 1 Bluetooth** | Pair & connect Bluetooth headphone in Windows Settings. Select Wired + BT (`Headphones ...`), start sharing. Verify music/video plays on both; test individual volume & mute. | Pending physical BT connection |
| 3 | **Bluetooth + Bluetooth** | Connect 2 BT headphones (or 1 internal BT + 1 USB BT audio transmitter). Select both, start sharing, tune `Delay +/-10 ms` if one lags behind the other. | Pending physical BT hardware |
| 4 | **Bluetooth + Bluetooth + Bluetooth** | Requires hardware/USB BT transmitters if laptop radio caps A2DP at 1–2 streams. Select all 3, verify continuous playback. | Pending physical BT hardware |
| 5 | **Wired + Bluetooth + Bluetooth** | Select Wired + 2 BT outputs, verify all 3 receive audio. | Pending physical BT hardware |
| 6 | **Wired + Wired + Bluetooth** | Select 2 Wired/USB outputs + 1 BT output, verify all 3 play simultaneously. | Pending physical BT hardware |

### Functional Stress Checks to Perform Physically
1. **Music & Video Playback:** Test YouTube / VLC / Spotify for 15–30 minutes for stability and low CPU/RAM.
2. **Disconnection Recovery:** Turn off one Bluetooth headphone mid-playback. Verify the app shows a disconnect notice and **continues playing uninterrupted** on the remaining 1–2 devices.
3. **Reconnection:** Power the Bluetooth headphone back on, click **Scan / Refresh** (or **Connect**), re-select it, and restart sharing.
4. **Volume & Mute Isolation:** Mute the Default Wired device and confirm Bluetooth headphones keep playing audio.
