# Dactyl

**English** · [Русский](README.ru.md)

Dactyl is a **fingerprint manager for Windows**. It helps you find the Windows Hello entry for a finger, replace individual fingerprints and test your reader.

Dactyl started with [BioKey Reset](https://github.com/tonix-mrt/BioKeyReset) by **Antonio Martorana**.

## Features

### Windows Hello fingerprints

- **Recognition.** Touch the sensor or swipe your finger across it, depending on the reader. Dactyl highlights the match in the list or on the hand diagram. The list shows fingerprints for the current account on the selected reader.
- **Enrollment.** You can specify which finger you’re enrolling. On swipe readers, the wizard shows when to swipe again. On touch sensors, it can suggest which part of your finger to use next.
- **Removal and replacement.** Remove individual fingerprints or replace entries assigned to a specific finger.

<p align="center">
  <a href="Assets/Screenshots/fingerprints-light.png"><img src="Assets/Screenshots/fingerprints-light.png" width="49%" alt="Fingerprint list with the matching right index finger highlighted"></a>
  <a href="Assets/Screenshots/fingerprints-dark.png"><img src="Assets/Screenshots/fingerprints-dark.png" width="49%" alt="The same match on the hand diagram with the fingerprint entry selected"></a>
</p>

<p align="center">
  <a href="Assets/Screenshots/enrollment-light.png"><img src="Assets/Screenshots/enrollment-light.png" width="49%" alt="Open finger selection menu with the left middle finger selected"></a>
  <a href="Assets/Screenshots/enrollment-dark.png"><img src="Assets/Screenshots/enrollment-dark.png" width="49%" alt="Scanning the selected finger with 6 of 9 touches accepted"></a>
</p>

> [!WARNING]
> Replacement removes the old fingerprint before the new scan begins. If enrollment stops, the previous entry cannot be restored. Make sure you have another way to sign in.

### Reader and driver

<p align="center">
  <a href="Assets/Screenshots/reader-light.png"><img src="Assets/Screenshots/reader-light.png" width="49%" alt="Sensor test waiting for a touch while other scanner controls are disabled"></a>
  <a href="Assets/Screenshots/reader-dark.png"><img src="Assets/Screenshots/reader-dark.png" width="49%" alt="Fingerprint count, indicator state and expanded sensor details"></a>
</p>

- **Sensor test.** Check whether the selected reader detects a touch or swipe, even with an unenrolled finger.
- **Device details.** View the sensor model, firmware version, device IDs, driver version and date, and on-device storage and processing capabilities.
- **Reader storage.** Compare the current user’s fingerprint count with the total number of entries stored on the reader.
- **Indicator light.** Choose whether the light turns on when the sensor activates.
- **Driver updates.** Dactyl checks Windows Update on request. Installing a driver package affects the computer and requires confirmation. Dactyl skips packages it cannot match to the reader by hardware ID and blocks installation if another connected device matches the same ID.

> [!WARNING]
> **Clearing the database** removes all users’ fingerprints from the reader, including those added on other computers.
>
> **Resetting ownership** can prevent everyone from signing in with a fingerprint until the reader is paired with the computer again. The number of resets may be limited.
>
> Dactyl cannot independently verify the outcome of either operation.

### Diagnostics and settings

<p align="center">
  <a href="Assets/Screenshots/overview-light.png"><img src="Assets/Screenshots/overview-light.png" width="49%" alt="Windows Biometric Service running with the option to restart it"></a>
  <a href="Assets/Screenshots/overview-dark.png"><img src="Assets/Screenshots/overview-dark.png" width="49%" alt="Reader disconnected, with the scanner card hidden and a prompt to check the connection"></a>
</p>

- **Windows Hello.** Check whether Windows allows biometric sign-in, whether Enhanced Sign-in Security (ESS) is enabled and whether the Windows Biometric Service is running.
- **Restart controls.** Start or restart the Windows Biometric Service, or restart the reader separately.
- **Compatibility.** The Settings page lists the features available for the selected reader and explains any limitations.
- **Log.** Copy up to 10,000 recent session entries, including error codes, operation durations and recognition statistics. The log indicates when earlier entries have been omitted.
- **Interface.** Dactyl remembers your home page, theme and fingerprint view. The interface follows the Windows display language by default. English, Russian, German, Spanish, Portuguese and Simplified Chinese are available.

<p align="center">
  <a href="Assets/Screenshots/settings-light.png"><img src="Assets/Screenshots/settings-light.png" width="49%" alt="Compatibility shows which actions require elevation"></a>
  <a href="Assets/Screenshots/settings-dark.png"><img src="Assets/Screenshots/settings-dark.png" width="49%" alt="Compatibility for a USB reader without enrolled fingerprints or support for reader storage controls"></a>
</p>

## Stack

The [application](Source/) uses C#, WPF and .NET 10. Dactyl manages Windows Hello fingerprints through the Windows Biometric Framework (WinBio). It uses the Windows Biometric Driver Interface (WBDI) and vendor commands for direct access to the reader.

## Platforms

**Most Dactyl features work with any fingerprint reader available through WinBio on Windows x64.** Regardless of the manufacturer, you can list, enroll, recognize, replace and remove Windows Hello fingerprints, test the sensor, switch between readers and check for driver updates.

The reader and its driver determine which sensor details are available and whether you can control the indicator light. Restarting a reader requires Windows build 19041 or later.

**Only three features require specific reader models.**

| Feature | Supported readers |
| --- | --- |
| Count fingerprints stored on the reader | Kensington VeriMark IT (`047D:8054`) with driver `6.0.20.1123`. A zero response from the driver does not confirm that the reader is empty |
| Clear the fingerprint database<br>Reset ownership | Kensington VeriMark IT (`047D:8054`) and Synaptics VeriMark IT OEM (`06CB:00D6`) |

Enrollment, Windows sign-in, recognition, reader restart, indicator control and the storage count were verified on the Kensington VeriMark IT with the driver listed above. Dactyl has not been tested on the Synaptics VeriMark IT OEM.

## Requirements

- To run Dactyl, install the [.NET 10 Desktop Runtime for x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The runtime is separate from the app and is required in every mode.
- Fingerprint management requires a compatible reader, its driver and biometrics enabled in Windows.
- Administrator privileges are required to install .NET, install Dactyl for all users and perform certain reader maintenance tasks.
- Building the app requires the .NET 10 SDK. Packaging also requires PowerShell 7.

## Operations

### Installation

#### Download and verify

Open the version you want on the [Dactyl releases page](https://github.com/CTravkin/Dactyl/releases). Under **Assets**, download `SHA256.txt` and one of these files.

- **`Dactyl_X.Y.Z.exe`** — Windows x64 installer with three installation modes.
- **`Dactyl_X.Y.Z.zip`** — portable version without an installer.

> [!IMPORTANT]
> The installer and app have no Authenticode signature. Microsoft Defender SmartScreen may flag the app as unrecognized, and Windows may show “Unknown publisher” when requesting administrator privileges.
>
> If you downloaded the file from an official Dactyl release and its checksum matches, you can select **More info → Run anyway** in SmartScreen. If a security policy blocks the app, contact your administrator.

<details>
<summary>How to verify the download</summary>

Open PowerShell in the download folder. In these examples for version 2.0.0, replace the filename with the name of the installer or ZIP you downloaded.

```powershell
Get-FileHash -Algorithm SHA256 .\Dactyl_2.0.0.exe
```

Compare the `Hash` value with the entry for that file in `SHA256.txt` from the same release. Letter case does not matter. If the values differ, do not run the file.

If you have [GitHub CLI](https://cli.github.com/), you can also verify that GitHub Actions built the file from Dactyl’s `release` branch.

```powershell
gh attestation verify .\Dactyl_2.0.0.exe --repo CTravkin/Dactyl --source-ref refs/heads/release
```

</details>

#### Choose an installation mode

**EXE installer.** Double-click the file, then choose a mode and a folder. For a regular installation, you can add Start menu and desktop shortcuts.

| Mode | Default folder | Administrator privileges |
| --- | --- | --- |
| Install for all users | `%ProgramFiles%\Dactyl` | Required |
| Install for me only | `%LOCALAPPDATA%\Programs\Dactyl` | Not required if .NET is already installed |
| Portable version | `Dactyl` at the root of the Windows drive, usually `C:\Dactyl` | Not required to extract to a writable folder |

For all users, choose a folder where standard users can read and run files but cannot modify them. For current-user and portable copies, use a folder only trusted users can modify.

If you start the wizard with `/LOG="path"` and select **Install for all users**, the elevated wizard appends `.allusers.log` to the log filename.

**ZIP archive.** Extract the entire archive into a separate folder. Keep `portable.ini` next to `Dactyl.exe`.

If .NET is missing, regular setup offers to download it from Microsoft. Installing the runtime requires administrator privileges even if you select **Install for me only**. You can extract a portable copy without .NET, but you must install the runtime separately before first use.

#### Unattended installation

This example installs Dactyl for the current user with .NET already installed.

```powershell
.\Dactyl_2.0.0.exe /CURRENTUSER /VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-
```

To install for all users, open PowerShell as administrator and replace `/CURRENTUSER` with `/ALLUSERS`. For a portable copy, use `/PORTABLE` instead of `/CURRENTUSER`. Use `/DIR="D:\Apps\Dactyl"` to choose another folder.

WinGet distributes .NET at machine scope. If the runtime is missing, install `Microsoft.DotNet.DesktopRuntime.10` with `--scope machine` before installing Dactyl with `--scope user`.

### Build

Run the build commands in PowerShell from the repository root.

#### Application

```powershell
dotnet build Source/Dactyl.csproj -c Release -p:Platform=x64
```

#### Release packages

The `./Installer/Build.ps1` script creates the installer `Dactyl_X.Y.Z.exe`, portable archive `Dactyl_X.Y.Z.zip` and checksum file `SHA256.txt` under `release/`. It downloads Inno Setup 7.2 Preview 1 and verifies its checksum. To use an existing compiler, pass `-Compiler <path-to-ISCC.exe>`.

### Run

Sign in to the Windows account whose fingerprints you want to manage. Open Dactyl using a shortcut or run `Dactyl.exe` from the app folder. You don’t need administrator privileges to manage Windows Hello fingerprints.

To run a local build, execute this command from the repository root.

```powershell
.\Source\bin\x64\Release\net10.0-windows\Dactyl.exe
```

### Usage

#### Administrator privileges in Dactyl

A shield on a button and **Available with elevation** under **Settings → Compatibility** mean the action is available once you approve a Windows User Account Control (UAC) prompt. Examples include restarting the reader and installing a driver. If Dactyl asks you to confirm the action, the UAC prompt appears after confirmation.

Check the app’s path before approving a UAC prompt. Once you approve the request, Windows starts a separate maintenance process and the status changes to **Available**. Dactyl reuses that process without another UAC prompt while it’s running. The process exits when you close the window.

#### Reader maintenance

Direct driver access briefly stops the Windows Biometric Service. Fingerprint sign-in is unavailable during that time. If another Dactyl window is waiting for a fingerprint or testing touch detection, leave that page or end the test before starting maintenance.

#### Preferences

Installed copies store preferences in `%LOCALAPPDATA%\Dactyl\settings.json`. Portable copies use `Data\settings.json` in the app folder. Windows Hello fingerprints do not travel with the portable copy.

### Verification

Run both commands from the repository root after building the app. The first command runs the [built-in tests](Tests/). The second lists detected readers and reports the status of the Windows Biometric Service.

```powershell
dotnet Source/bin/x64/Release/net10.0-windows/Dactyl.dll --self-test
dotnet Source/bin/x64/Release/net10.0-windows/Dactyl.dll --probe
```

## Branches

| Branch | Purpose |
| --- | --- |
| `dev` | Default branch for development and testing |
| `release` | [Prepare and publish releases](Installer/Release.md) from verified code |
