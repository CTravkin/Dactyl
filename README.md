# Dactyl

**English** · [Русский](README.ru.md)

Dactyl is a **fingerprint manager for Windows**. It helps you identify Windows Hello entries by touch and diagnose problems with the reader, its driver or the Windows Biometric Service. The list covers only the Windows account running Dactyl.

Dactyl started with [BioKey Reset](https://github.com/tonix-mrt/BioKeyReset) by **Antonio Martorana**.

## Features

### Windows Hello fingerprints

- **Touch to identify.** With the **Fingerprints** tab open and the window in focus, touch the reader to highlight the matching entry in the list or on the hand diagram. Dactyl reports a failed scan separately from a scan with no match.
- **Enrollment.** Choose a finger on the diagram or from the list, or leave it unspecified. The wizard shows scan progress and adapts its prompts to the number and placement of touches requested by the sensor. It asks for confirmation before saving.
- **Removal and replacement.** Remove an individual entry or replace it if it was assigned to a finger during enrollment. After deletion, Dactyl checks the enrollment list to verify that the entry is gone.

Entries without an assigned finger have a number. Each entry also shows its WinBio code, which identifies a slot Windows can reuse.

> [!WARNING]
> Replacing a fingerprint removes the previous enrollment before the new scan begins. If enrollment stops, the old fingerprint cannot be restored. Make sure you have another way to sign in.

### Reader and driver

- **Reader selection.** Dactyl selects a single connected reader automatically. If several are connected, a selector appears at the bottom of the sidebar.
- **Sensor test.** Check whether the selected sensor responds to a touch without identifying a fingerprint.
- **Indicator light.** Choose whether the light turns on when the sensor activates.
- **Device details.** Inspect the sensor model and manufacturer, firmware version, device IDs, driver version and date, and INF filename. Dactyl also shows whether the sensor reports support for on-device storage, processing, matching and encryption.
- **Reader storage.** Read the storage count on demand and compare the total across all accounts with the number of fingerprints enrolled for the current user.
- **Driver updates.** On request, Dactyl searches Windows Update for packages matching the reader’s hardware IDs. Installation requires separate confirmation.

> [!WARNING]
> **Clearing the database** removes fingerprints for all users from the reader, including prints added on other computers.
>
> **Resetting ownership** can prevent everyone from signing in with a fingerprint until the reader is paired with the computer again. The number of resets may be limited.
>
> Both operations require confirmation. Dactyl reports when the command was sent but cannot independently verify the result.

### Diagnostics and settings

- **Windows Hello status.** The Overview tab shows the Windows build, app privileges and Enhanced Sign-in Security (ESS) status. Check whether Windows allows biometrics and biometric sign-in.
- **Restart controls.** Start or restart the Windows Biometric Service, or restart the reader separately through Plug and Play.
- **Compatibility.** In Settings, you can see which features the selected reader supports and how the driver, Windows policies and service status affect availability. Dactyl hides unavailable controls on the other tabs.
- **Log.** Review session events, operation durations, error codes and recognition statistics. You can copy or clear the log.
- **Interface.** Choose a home page and use the light or dark theme, or follow the system theme. The interface follows the Windows display language by default. You can also select English, Russian, German, Spanish, Portuguese or Simplified Chinese.

## Stack

The [application](Source/) uses C#, WPF and .NET 8. Dactyl manages enrollments through the Windows Biometric Framework (WinBio). Direct sensor access uses the Windows Biometric Driver Interface (WBDI) and vendor commands. Dactyl briefly stops the Windows Biometric Service for direct driver access. Fingerprint sign-in is unavailable during that time.

## Platforms

Dactyl runs on Windows x64. Restarting a reader requires Windows build 19041 or later.

| Reader | Support and limitations |
| --- | --- |
| Kensington VeriMark IT (`047D:8054`) | Enrollment, Windows sign-in, recognition, reader restart, indicator control and the storage count were verified with driver `6.0.20.1123` |
| Synaptics VeriMark IT OEM (`06CB:00D6`) | Supported in code. Untested on physical hardware |
| Other readers | Available features depend on Windows and the driver. Vendor commands are disabled |

Database clearing and ownership reset are available only for the two VeriMark IT models listed above.

The **storage count** is available only for the Kensington model and driver listed above. During testing, adding and removing a fingerprint changed the count from 4 to 5 and back to 4. Dactyl accepts counts from 1 to 10 in that response format. A zero response does not confirm that the reader is empty.

## Requirements

- Running the app requires the [.NET 8 Desktop Runtime for x64](https://dotnet.microsoft.com/en-us/download/dotnet/8) and administrator privileges.
- Building from source requires the .NET 8 SDK.
- Fingerprint management requires a compatible reader, its driver and biometrics enabled in Windows.

Dactyl saves the language, theme, home page and fingerprint view in `%LOCALAPPDATA%\Dactyl\settings.json`. If this file is missing on first launch, Dactyl imports existing BioKey Reset preferences.

## Operations

Run the following commands in PowerShell from the repository root.

### Build

```powershell
dotnet build Source/Dactyl.csproj -c Release -p:Platform=x64
```

### Run

```powershell
.\Source\bin\x64\Release\net8.0-windows\Dactyl.exe
```

### Verification

The first command runs the [built-in tests](Tests/). The second lists detected readers and reports the status of the Windows Biometric Service.

```powershell
dotnet Source/bin/x64/Release/net8.0-windows/Dactyl.dll --self-test
dotnet Source/bin/x64/Release/net8.0-windows/Dactyl.dll --probe
```

## Links

- [Original BioKey Reset source, documentation and license](Upstream/) at [commit dfd2af8](https://github.com/tonix-mrt/BioKeyReset/tree/dfd2af8ef7fd862787de7466968b1bb204bd6f97)
- [MIT license](LICENSE) · [BioKey Reset copyright and license](NOTICE)
