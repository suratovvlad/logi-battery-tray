# Logi Battery Tray

A Windows 11 tray utility that discovers compatible Logitech mice and keyboards over Unifying, Bolt, LIGHTSPEED, and Bluetooth. Battery data comes from the receiver over HID++ or from Windows for a connected Bluetooth device.

[Download the Windows x64 installer](https://github.com/suratovvlad/logi-battery-tray/releases/latest/download/LogiBatteryTray-Setup-x64.exe) · [All releases](https://github.com/suratovvlad/logi-battery-tray/releases)

Click the tray icon to show or hide the WinUI 3 panel. The panel lists detected mice and keyboards and their connection types. Choose a device in **Tray mouse** or **Tray keyboard** to pin it. **Automatic** picks an available device of the matching type. The upper battery is the mouse and the lower battery is the keyboard. An outline turns red at 15% or below, or when a device reports a low or critical battery state.

Readings update once a minute, and the panel has a manual refresh button. Devices that provide only a charge state show that state. Percentages prefixed with `~` are estimates based on the battery voltage. A sleeping device shows its last known level if the app has received one in the current session.

Unifying is tested with M720 Triathlon and K850. Bolt, LIGHTSPEED, and Bluetooth support depends on the receiver, device firmware, and whether a charge reading is available. The Bluetooth list excludes disconnected Windows pairings.

The installer runs per user and includes the required runtimes. Releases also offer a portable executable and SHA-256 checksums. The tray icon may appear in the hidden-icons area near the clock. The app can run alongside Logi Options+.

## Build

On Windows, install the .NET 8 SDK and Inno Setup 6, then run in PowerShell:

```powershell
dotnet publish src/LogiBatteryTray/LogiBatteryWinUI.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeAllContentForSelfExtract=true -p:EnableCompressionInSingleFile=true -o dist/app
./installer/Build-Installer.ps1 -Version 1.0.0
```

GitHub Actions builds and checks the installer on push and pull request. Push a tag such as `v1.0.0` to publish a GitHub Release.

## Signing releases

The workflow supports [Azure Artifact Signing](https://learn.microsoft.com/en-us/azure/artifact-signing/) for the portable executable and setup program. Without a configured signing identity the workflow publishes unsigned binaries, which Windows may flag as unfamiliar. Signed builds display the verified publisher and can still be subject to [SmartScreen reputation checks](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation).

To enable public-trust signing, create and validate a public-trust certificate profile in Azure, give the signing identity the **Artifact Signing Certificate Profile Signer** role, and configure GitHub OIDC for the `windows-release` environment. In Azure, use the subject `repo:suratovvlad/logi-battery-tray:environment:windows-release` with the GitHub issuer `https://token.actions.githubusercontent.com` and audience `api://AzureADTokenExchange`. Restrict the environment's deployments to release tags.

Add these variables to the GitHub environment:

| Variable | Value |
|---|---|
| `AZURE_CLIENT_ID` | Microsoft Entra application or managed identity client ID |
| `AZURE_TENANT_ID` | Microsoft Entra tenant ID |
| `AZURE_SUBSCRIPTION_ID` | Azure subscription ID |
| `AZURE_SIGNING_ENDPOINT` | Regional Artifact Signing endpoint |
| `AZURE_SIGNING_ACCOUNT` | Artifact Signing account name |
| `AZURE_SIGNING_PROFILE` | Public-trust certificate profile name |
| `WINDOWS_SIGNING_ENABLED` | `true` after the profile and OIDC are configured |

The signing job verifies Authenticode on both downloads before publishing. The Inno Setup uninstaller generated during installation is outside this signing step.

## License

Logi Battery Tray is licensed under the [MIT License](LICENSE).
