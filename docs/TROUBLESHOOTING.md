# Troubleshooting & Technical Limitations Guide

## 1. Bluetooth Headphone Shows "Disconnected" or Won't Connect
* **Cause:** Windows requires Bluetooth pairing first, or the headphone is currently connected to a mobile phone.
* **Fix:**
  1. Turn off Bluetooth on nearby phones or put the headphone in pairing/ready mode.
  2. Click **Bluetooth Settings** inside the app (opens `ms-settings:bluetooth`) and pair/connect the headphone once.
  3. Click **Scan / Refresh** in Universal Audio Share.

## 2. Only One Bluetooth Headphone Plays Audio at a Time
* **Cause:** Most laptop Bluetooth adapters and Classic Bluetooth A2DP (`BthA2dp.sys`) only allow **1 active stereo A2DP stream** on the internal radio.
* **Fix:**
  * Use **1 Bluetooth + 1–2 Wired/USB** earphones, **OR**
  * Plug **1–2 USB Bluetooth Audio Transmitters** (dongles that appear as `USB Audio` devices in Windows) so Windows treats them as independent USB outputs.

## 3. Low-Quality / Mono Audio on Bluetooth (`Headset` vs `Headphones`)
* **Cause:** Selecting **`Headset (... Hands-Free)`** instead of **`Headphones (... Stereo)`**, or having another app (Zoom/Discord/Meet) keeping the Bluetooth microphone open.
* **Fix:**
  * Uncheck `Headset (...)` and select **`Headphones (...)`**.
  * Close voice-call apps or set your laptop's built-in microphone as the Windows Default Input device.

## 4. Wired Earphone Plays Slightly Ahead of Bluetooth Headphone
* **Cause:** Bluetooth A2DP wireless encoding and radio buffering add ~120–200 ms of hardware delay compared to wired outputs.
* **Fix:**
  * **Between two secondary devices** (e.g., two Bluetooth headphones, or Wired #2 + Bluetooth): use the **`Delay -10 / +10 ms`** buttons on the faster device to align them.
  * **When the Wired device is your Windows Default Output:** Windows media apps send audio directly to the Default device without going through our buffer, so artificial delay cannot be added to the Default device itself. To sync Wired + Bluetooth by delaying Wired, set an unused muted output (like `Speaker` or `HDMI`) as the Windows Default device, mute it, and select Wired + Bluetooth in the app.

## 5. No Sound or Silence on Secondary Output
* Check that **Master Volume** and the device's **Individual Volume** are above 0% and **Unmuted**.
* Ensure media is actively playing on Windows (Spotify, browser, VLC).
* Click **Stop Sharing**, **Scan / Refresh**, and **Start Sharing** again if you changed Windows Default Output mid-session.
