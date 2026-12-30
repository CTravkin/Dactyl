# Dactyl

**English** · [Русский](README.ru.md)

Dactyl is a **fingerprint manager for Windows**. It helps you find the Windows Hello entry for a finger, replace individual fingerprints and test your reader.

Dactyl started with [BioKey Reset](https://github.com/tonix-mrt/BioKeyReset) by **Antonio Martorana**.

## Features

### Windows Hello fingerprints

- **Recognition.** Touch the sensor or swipe your finger across it, depending on the reader. Dactyl highlights the match in the list or on the hand diagram. The list shows fingerprints for the current account on the selected reader.
- **Enrollment.** You can specify which finger you’re enrolling. On swipe readers, the wizard shows when to swipe again. On touch sensors, it can suggest which part of your finger to use next.
- **Removal and replacement.** Remove individual fingerprints or replace entries assigned to a specific finger.

> [!WARNING]
> Replacement removes the old fingerprint before the new scan begins. If enrollment stops, the previous entry cannot be restored. Make sure you have another way to sign in.

### Reader and driver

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

- **Windows Hello.** Check whether Windows allows biometric sign-in, whether Enhanced Sign-in Security (ESS) is enabled and whether the Windows Biometric Service is running.
- **Restart controls.** Start or restart the Windows Biometric Service, or restart the reader separately.
- **Compatibility.** The Settings page lists the features available for the selected reader and explains any limitations.
- **Log.** Copy up to 10,000 recent session entries, including error codes, operation durations and recognition statistics. The log indicates when earlier entries have been omitted.
- **Interface.** Dactyl remembers your home page, theme and fingerprint view. The interface follows the Windows display language by default. English, Russian, German, Spanish, Portuguese and Simplified Chinese are available.

## Stack

The [application](Source/) uses C#, WPF and .NET 10. Dactyl manages Windows Hello fingerprints through the Windows Biometric Framework (WinBio). It uses the Windows Biometric Driver Interface (WBDI) and vendor commands for direct access to the reader.

Direct driver access briefly stops the Windows Biometric Service. Fingerprint sign-in is unavailable during that time. If another Dactyl window is waiting for a fingerprint or testing touch detection, leave that page or end the test before starting maintenance.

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

- To run Dactyl, install the [.NET 10 Desktop Runtime for x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0). The runtime is separate from the app.
- Fingerprint management requires a compatible reader, its driver and biometrics enabled in Windows.
- Building from source requires the .NET 10 SDK.

## Installation

The x64 installer offers installation for all users, the current user or a portable folder. Start menu and desktop shortcuts are optional. If .NET is missing, Setup offers to install it for the computer. The portable ZIP requires the same runtime on the destination computer.

Installed copies use `%LOCALAPPDATA%\Dactyl\settings.json`. A `portable.ini` file next to the executable selects `Data\settings.json` in that folder. Only app preferences travel with the portable copy.

Windows Hello uses the account running Dactyl. A shield marks actions that need elevation. Windows requests administrator privileges for a separate maintenance process. When an action has a confirmation dialog, the elevation prompt follows confirmation. Dactyl reuses it until the window closes. Compatibility shows **Available with elevation** until access is granted.

For unattended installation, add `/VERYSILENT /SUPPRESSMSGBOXES /NORESTART /SP-` to one of the following modes.

| Switch | Destination |
| --- | --- |
| `/ALLUSERS` | Program Files, requires elevation |
| `/CURRENTUSER` | Programs in the current user profile |
| `/PORTABLE` | `Dactyl` at the root of the Windows drive |

Use `/DIR="D:\Apps\Dactyl"` to choose another folder. For a fully unattended per-user installation without elevation, install .NET 10 Desktop Runtime x64 first. WinGet distributes the runtime at machine scope. Before installing Dactyl with an explicit `--scope user`, install `Microsoft.DotNet.DesktopRuntime.10` with `--scope machine`. Portable extraction works without .NET.

For all users, choose a folder where standard users can read and run files but cannot modify them. For current-user and portable copies, use a folder only trusted users can modify. Check the executable location before granting elevation. When you select all users interactively with `/LOG="path"`, the second wizard appends `.allusers.log` to the log filename.

## Operations

Run the following commands in PowerShell from the repository root.

### Build

```powershell
dotnet build Source/Dactyl.csproj -c Release -p:Platform=x64
```

### Package

Run `./Installer/Build.ps1` in PowerShell 7 to build the installer `Dactyl_X.Y.Z.exe`, portable archive `Dactyl_X.Y.Z.zip` and checksums `SHA256.txt` under `release/`. The script downloads a pinned Inno Setup 7.2 Preview 1 compiler unless supplied with `-Compiler <path-to-ISCC.exe>`.

### Run

```powershell
.\Source\bin\x64\Release\net10.0-windows\Dactyl.exe
```

### Verification

The first command runs the [built-in tests](Tests/). The second lists detected readers and reports the status of the Windows Biometric Service.

```powershell
dotnet Source/bin/x64/Release/net10.0-windows/Dactyl.dll --self-test
dotnet Source/bin/x64/Release/net10.0-windows/Dactyl.dll --probe
```
