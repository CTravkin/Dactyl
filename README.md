# Dactyl

**English** · [Русский](README.ru.md)

Dactyl is a **fingerprint manager for Windows**. It shows which fingerprints belong to the current Windows Hello account and highlights the matching entry when you touch the reader. You can add a fingerprint, assign it to a finger during enrollment, replace it or remove it.

Dactyl also checks the sensor, restarts the reader or the Windows Biometric Service and looks for driver updates through Windows Update. If several readers are connected, select one at the bottom of the sidebar.

Dactyl started with [BioKey Reset](https://github.com/tonix-mrt/BioKeyReset) by **Antonio Martorana**.

## Getting started

Dactyl runs on 64-bit Windows and requires the [.NET 8 Desktop Runtime for x64](https://dotnet.microsoft.com/en-us/download/dotnet/8) and administrator privileges. Build the app from source using the commands below and run `Dactyl.exe` from `Source/bin/x64/Release/net8.0-windows/`.

**Settings → Compatibility** lists the features available for the selected reader and explains what prevents others from working. Availability depends on the driver, Windows biometric policies and access to the device. Unavailable controls are hidden.

The interface follows the Windows display language by default. English, Russian, German, Spanish, Portuguese and Simplified Chinese are available. Dactyl saves the language, theme, home page and fingerprint view in `%LOCALAPPDATA%\Dactyl\settings.json`. On first launch it imports existing BioKey Reset preferences.

## Fingerprints and reader storage

- **Fingerprints** uses the Windows Biometric Framework (WinBio) to list enrollments for the account running Dactyl. Touch the sensor while this page is active to identify an entry in the list or hand view. A WinBio code identifies a slot that Windows can reuse.
- **Scanner** shows the sensor and driver details. A manual read can also report how many fingerprints the reader stores across accounts. Direct access to the driver briefly interrupts Windows Hello.
- **Log** shows events from the current session. You can copy the log for troubleshooting.

> [!WARNING]
> Replacing a fingerprint removes the old enrollment before scanning the new one. If enrollment stops, the previous fingerprint cannot be restored. Make sure you have another way to sign in.
>
> Clearing the reader database targets all accounts, including fingerprints added on other computers. Resetting ownership can prevent fingerprint sign-in until the reader is paired again. The number of resets may be limited. Dactyl cannot independently confirm either outcome.

## Reader compatibility

| Reader | What to expect |
| --- | --- |
| Kensington VeriMark IT (`047D:8054`) | Tested with driver `6.0.20.1123`. Verified enrollment, Windows sign-in, recognition, device restart, indicator control and the storage count |
| Synaptics OEM (`06CB:00D6`) | The driver profile includes database clearing and ownership reset. This hardware has not been tested |
| Other readers | Account operations use WinBio. Sensor details and indicator control depend on the Windows Biometric Driver Interface (WBDI). Vendor-specific commands are disabled |

On the tested VeriMark IT, adding and removing one fingerprint changed the reported count from 4 to 5 and back to 4. Dactyl displays a count only for this model and driver when the reply matches the tested format and reports 1–10 entries. A zero reply does not establish that the reader is empty.

Device restart uses Windows Plug and Play. Driver checks run on request. Installation requires a compatible Windows Update offer and separate confirmation.

## Build and test

Install the .NET 8 SDK and run these commands from the repository root on Windows.

```powershell
dotnet build Source/Dactyl.csproj -c Release -p:Platform=x64
dotnet Source/bin/x64/Release/net8.0-windows/Dactyl.dll --self-test
```

[Source](Source/) contains the WPF application. [Tests](Tests/) contains the built-in checks. [Upstream](Upstream/) preserves the original BioKey Reset source, documentation and license at [dfd2af8](https://github.com/tonix-mrt/BioKeyReset/tree/dfd2af8ef7fd862787de7466968b1bb204bd6f97).

## License

[MIT](LICENSE) · [Third-party notice](NOTICE)
