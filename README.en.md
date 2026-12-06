<p align="center">
  <img src="VkDriver.App/Assets/logo.png" width="128" alt="VK Driver logo">
</p>

<h1 align="center">VK Driver for Windows</h1>

<p align="center">
  An unofficial WinUI 3 desktop driver for Valkyrie peripherals
</p>

<p align="center">
  <a href="README.md">简体中文</a>
</p>

> [!IMPORTANT]
> This is an unofficial community project. It is not affiliated with, authorized by, or endorsed by Valkyrie or its affiliates.

> [!WARNING]
> In `0.1.4`, M2 Pro hardware key writes remain disabled by default. An experimental safe side-key write mode can be enabled manually in Settings. It only permits writing one side button at a time and validates the ACK header, length marker, status, and command echo. Hardware key-matrix readback is not available, so a successful ACK does not prove that the left, right, or middle button was left unchanged. If the mouse already shows button cross-triggering, a stuck button, or unresponsive input, do not enable this feature; disconnect the receiver and recover with the official driver first.

## Overview

VK Driver is a Windows desktop utility built with WinUI 3 and direct HID access. It does not require a local background service, does not use network services, and does not collect telemetry.

Currently supported hardware:

- Valkyrie M5 Pro
- Valkyrie MAG75 Max
- Valkyrie M2 Pro

## Features

- Automatic detection of connected devices; unavailable models stay hidden
- DPI slots, LED colors, and report-rate configuration
- Mouse tuning, sensor settings, sleep, and debounce controls
- Key remapping, key combinations, and macro recording
- Experimental M2 Pro safe side-key writes (disabled by default, one key per single frame)
- Magnetic-switch tuning, RT, DKS, MT, TGL, SnapKey, and related advanced-key modes
- Receiver-screen clock, image, GIF, monitor, and custom-canvas content
- Automatic clock synchronization with last/next sync information
- Manual update checks against the latest GitHub release
- Per-application profiles selected by executable
- Automatic application of matching profiles, with only changed settings written to hardware
- Launch at login, start-to-tray, and close-to-tray support
- Isolation between global settings and application-specific settings

## Device Support

| Device | Type | Status |
|---|---|---|
| **M5 Pro** | Mouse with a 160×80 receiver screen | Primary support |
| **M2 Pro** | Mouse with a 128×128 receiver screen | Supported; hardware key writes are disabled by default, with opt-in experimental safe side-key writes |
| **MAG75 Max** | 79-key magnetic keyboard with rotary knob | Experimental; some advanced functions need more hardware validation |

Support is currently limited to these three devices for a simple reason: the project developer only owns these three models and can therefore use them for development, debugging, and hardware validation. Other models cannot be implemented or verified reliably without physical devices, so they are not currently listed as officially supported hardware.

The device catalog also contains VID/PID and protocol entries for M1 Pro, M2, M3, and M3 Pro. These models have not reached the same level of support as the three devices above and should not be treated as an official support commitment.

## Requirements

- Windows 10 version 19041 or newer, or Windows 11
- Windows App Runtime 1.6
- .NET 8 SDK
- Visual Studio 2022 Build Tools with Universal Build Tools

The primary test environment is Windows x64. ARM64 configurations exist in the solution but have not been systematically tested on hardware.

## Download

Download from [GitHub Releases](https://github.com/IoriMaboroshi/vkdriver-winui3-unofficial/releases):

- `VkDriver-Setup-<version>-win-x64.exe`: Windows x64 installer
- `VkDriver-v<version>-win-x64-portable.zip`: portable archive
- `SHA256SUMS.txt`: download checksums

The installer is currently unsigned, so Windows SmartScreen may display an "Unknown publisher" warning.

## Build From Source

Use Visual Studio MSBuild. A plain `dotnet build` does not correctly build the current WinUI 3 project.

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  VkDriver.sln -restore -p:Configuration=Debug -p:Platform=x64 -v:m -nologo
```

Run the Debug build:

```powershell
& '.\VkDriver.App\bin\x64\Debug\net8.0-windows10.0.19041.0\VkDriver.App.exe'
```

Release build:

```powershell
& 'C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe' `
  VkDriver.sln -restore -p:Configuration=Release -p:Platform=x64 -v:m -nologo
```

## Usage

1. Exit or close the vendor driver so multiple applications do not access the same HID device at once.
2. Start VK Driver and select a connected device.
3. Settings changed under the global profile are written directly to hardware.
4. Select or add an application profile in the title bar to keep that program's settings separate.
5. VK Driver detects when the matching program starts and applies its profile automatically.
6. The window can be minimized to the system tray; use the tray menu to restore or exit the application.

## Known Limitations

- The application cannot reliably share a device with the vendor utility at the same time.
- M2 Pro hardware key writes are disabled by default. The experimental safe side-key mode in `0.1.4` only permits writing one forward or back button at a time. It has no hardware key-matrix readback, and a passing ACK check does not prove that the left, right, or middle button matrix was left unchanged. Automatic application-profile switching still does not write M2 key settings.
- The experimental M2 Pro side-key write path has not completed end-to-end physical button validation. If any input anomaly appears after use, disconnect the receiver immediately and recover with the official driver.
- Some wireless devices temporarily reject reads or writes while sleeping; wake the device and retry.
- Magnetic-switch travel calibration generally requires the MAG75 Max to be connected by USB.
- Complete hardware audio-reactive effects, including music rhythm, are not yet fully implemented.
- Firmware updating is not supported.
- Some advanced features have only been validated on specific firmware versions.
- No signed installer is currently provided, so Windows SmartScreen may warn when running release binaries.

## Data and Privacy

- Settings are stored under `%LOCALAPPDATA%\VkDriver`.
- The application has no account system, cloud synchronization, analytics, or telemetry upload.
- Debug builds may create HID, crash, or synchronization diagnostics under `%TEMP%`.
- Remove personal information, serial numbers, and sensitive paths before posting issue logs.

## Project Layout

```text
VkDriver.App/      WinUI 3 UI, device integration, and interaction logic
VkDriver.Core/     HID transport, protocol codecs, and shared data models
VkDriver.sln       Visual Studio solution
```

## Safety Notice

This software sends low-level HID configuration commands that have not been certified by the device manufacturer. Incorrect settings, firmware differences, or interrupted writes may cause unexpected device behavior. Make sure you can restore the device through official tools or hardware recovery methods before use.

The software is provided "as is", without warranties or conditions of any kind. You assume all risk associated with its use.

## Third-Party Assets

The source code is licensed under the MIT License.

Product images, receiver animations, and other vendor assets under `VkDriver.App/Assets` are used only for device identification and compatibility presentation. They are **not covered by the MIT License**, and all rights remain with their respective owners. Forks and redistributions must independently verify their right to use those assets or remove them when necessary.

Valkyrie, M5 Pro, MAG75 Max, M2 Pro, and related names and marks belong to their respective owners.

## Contributing

Before opening an issue or pull request:

- Do not include vendor installers, firmware, decompiled output, or raw capture files.
- Do not publish local usernames, absolute paths, serial numbers, or other private information.
- Include the device model, firmware version, connection type, and exact reproduction steps.
- Describe the hardware testing performed for any change that writes to a device.

## License

The source code is licensed under the [MIT License](LICENSE). Vendor images and animations are excluded from that license.
