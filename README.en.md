<div align="center">

[Русский](README.md) · **English**

<img src="docs/images/icon.png" width="88" alt="">

# keenetic-client

View Keenetic devices, switch access policies and track traffic from one Windows app.

[![GitHub Release](https://img.shields.io/github/v/release/laZuR1s/keenetic-client?label=release&color=ffb365&labelColor=27272e)](https://github.com/laZuR1s/keenetic-client/releases/latest)
![Windows x64](https://img.shields.io/badge/Windows-10%20%26%2011%20x64-393940?labelColor=27272e)
[![Downloads](https://img.shields.io/github/downloads/laZuR1s/keenetic-client/total?color=393940&labelColor=27272e)](https://github.com/laZuR1s/keenetic-client/releases)

[![Download setup](https://img.shields.io/badge/Download-Setup%20x64-ffb365?style=for-the-badge&labelColor=27272e)](https://github.com/laZuR1s/keenetic-client/releases/latest/download/keenetic-client-setup.exe)

[Portable x64](https://github.com/laZuR1s/keenetic-client/releases/latest/download/keenetic-client.exe) · [Release notes](https://github.com/laZuR1s/keenetic-client/releases/latest) · [Report an issue](https://github.com/laZuR1s/keenetic-client/issues/new)

</div>

**0.3** adds an installer, in-place updates with restart, the Glass interface, English localization and a connection setup wizard.

| Clients and policies | My profile and traffic |
| :--- | :--- |
| ![Clients](docs/images/en-clients.png) | ![Traffic](docs/images/en-profile.png) |

<details>
<summary>Settings, appearance and tray menu</summary>

| Settings | Accent color and blur |
| :--- | :--- |
| ![Settings](docs/images/en-settings.png) | ![Glass](docs/images/en-appearance.png) |

<img src="docs/images/en-tray.png" width="260" alt="Tray menu">

</details>

_Screenshots use sample devices, policies and traffic data._

## Installation

Use Windows 10 build 19041 or later, or Windows 11, on x64. Both downloads include .NET. You need network access to your Keenetic router and an account with permission to perform the actions you choose. Compatibility depends on the model, KeeneticOS version and installed components.

| File | When to use it |
| --- | --- |
| **`keenetic-client-setup.exe`** | Recommended for regular use. Select a folder and install. Setup adds a Start menu shortcut, offers a desktop shortcut and launches the app. Uninstall through Windows Settings. |
| **`keenetic-client.exe`** | Move it to a permanent, writable folder and run it directly. A good way to try the app. Preferences stay in your Windows profile. |

Both editions share data within your Windows account. Exit the running client from the tray before switching editions.

## Getting started

1. **Sign in to Keenetic.** Enter the router's management address, username and password. Include the HTTPS scheme explicitly when available. On the next launch, the client restores the session and attempts to sign in again if necessary.
2. **Select a device** in Clients. Its card shows the connection status, addresses and policy. Choose an existing router policy and click Apply. The device must be registered in Keenetic before you can change its policy.
3. **Click Set as primary** on the device card. In My profile, choose another device or switch its policy directly. The app remembers your primary device for each router address.
4. **Right-click the tray icon** to open the window, change the primary device or its policy, or exit. In Settings you can start the app at sign-in, start minimized and minimize to the tray on close.

### Traffic and appearance

The chart shows traffic for the registered primary device over 3 minutes, 1 hour, 3 hours or 24 hours. While the profile is visible, the app normally polls every 3 seconds. Speeds are in Mbps. Download and upload totals use the available intervals. The router must provide traffic statistics.

In **Settings → Appearance and language**, select English or Russian, choose one of six accent colors, adjust transparency and blur, or reset the appearance. The 0–100 slider caps actual transparency at 30%. Background blur requires a supported Windows 11 system. High contrast and disabled transparency effects limit the available options.

## Connection configuration

> [!WARNING]
> Back up Keenetic settings and keep the original working file with its keys before making changes. Make sure you can reach the router locally. Replacing a connection may interrupt access for every device that uses it.

Open **Settings → Connection settings → Import configuration**. Select the file and review the summary before confirming.

- **Format.** The wizard accepts a subset of WireGuard and AmneziaWG `.conf` files up to 1 MiB. Use one interface with a single /32 IPv4 address and one peer. DNS entries in the file are ignored. IPv6 prefixes in AllowedIPs are preserved without creating separate IPv6 routes.
- **Requirements.** Enable the WireGuard component and use an account with HTTP and CLI permissions. Creation requires stable KeeneticOS 5.0 or later. Some AmneziaWG options require 5.1 or 5.2. Replacement requires 5.2 or later. The wizard stops on detected incompatibilities or routing conflicts.
- **No tunnel.** Create a connection and choose routing for the Default policy. Select all IPv4 traffic, the built-in list or a custom `.txt`, `.list` or `.cidr` file with 1–2,000 entries. Enter one domain, IPv4 address or CIDR network per line. Domain rules require the router's DNS proxy, clients using the router for DNS and `0.0.0.0/0` in AllowedIPs. Routing all IPv4 traffic requires a direct /32 route to the server through your ISP. Creation stops if other policies could inherit the routes.
- **One tunnel.** Replace the profile with one of the same type on the existing interface, keeping its name, routes and device assignments. AllowedIPs must include `0.0.0.0/0` and cover the existing IPv6 networks. A disabled connection will be enabled. Automatic replacement is blocked if there are multiple tunnels.

**Recovery.** If the old key is unavailable, select the original file or explicitly confirm replacement without rollback. The latter overwrites the keys and requires manual recovery. Even with the key, automatic recovery can fail. After an interrupted creation, check the interface, domain group and routes in Keenetic. Reopening the wizard with a pending operation may offer rule recovery. There is no standalone route editor in 0.3.

## Updates

**Starting with 0.3**, the app checks GitHub for the latest stable release at startup. You can also select Check for updates in Settings. After confirmation, an installed copy downloads Setup and a portable copy downloads the client. The app verifies the file, updates in place and restarts. If startup fails, the updater attempts to restore the previous executable.

**Upgrading from 0.2.2.1 or earlier.** The 0.2.2.1 downloader saves a portable EXE to Downloads. Exit the old copy from the tray. To install, download Setup from the release page. To stay portable, replace the old file in its permanent folder and keep its name. Check the version in About and verify the startup path. An installed copy repairs an enabled startup entry. If Windows disabled it, check Startup apps in Task Manager. Old executables in Downloads remain on disk.

## Data and security

- The client contacts the Keenetic API directly. Addresses without a scheme use HTTP. HTTP provides no transport encryption for connection data, including keys during import. Use a trusted network and HTTPS with a valid certificate where available.
- The sign-in profile, cookies and operation history use Windows DPAPI for the current user. Local data is stored in `%LOCALAPPDATA%\KeeneticClients`. The primary device is stored separately. Appearance and startup settings use the user registry. Select Sign out to clear the saved login.
- The operation history excludes private keys. Original files stay where you saved them. For updates, the client checks the download URL, size, GitHub Releases SHA-256 digest and executable version.

## Build from source

Use Windows x64, PowerShell and the .NET 10 SDK. The client uses C# and WPF, and the installer uses WinForms. The first package restore requires NuGet access.

```powershell
git clone https://github.com/laZuR1s/keenetic-client.git
cd keenetic-client
dotnet build keenetic-client.slnx -c Release
./Setup/Publish.ps1
```

The build command compiles the client. The script publishes both self-contained executables to a separate folder under `Builds/Releases/`.

| Directory | Contents |
| --- | --- |
| [Domain](Domain) | Device and policy models |
| [Presentation](Presentation) | Windows, charts, themes and tray menu |
| [Infrastructure](Infrastructure) | Router API, local storage and updates |
| [Setup](Setup) · [Tests](Tests) | Installer and separate checks |

[Project map (RU)](КАРТА.md) · [Build notes (RU)](docs/build.md)

## Feedback

Include the app, Windows and KeeneticOS versions, steps to reproduce and the error message. Redact addresses, device names and keys from screenshots. Do not attach connection profiles.

[GitHub Issues](https://github.com/laZuR1s/keenetic-client/issues) · [Source](https://github.com/laZuR1s/keenetic-client) · [All releases](https://github.com/laZuR1s/keenetic-client/releases) · [@laZuR1s](https://github.com/laZuR1s)
