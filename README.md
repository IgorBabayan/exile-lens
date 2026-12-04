<h1 align="center">Exile Lens</h1>

<p align="center"><strong>Inspect smarter. Trade faster. Map safer.</strong></p>

<p align="center">
  An open-source Path of Exile and Path of Exile 2 trade overlay, item price checker, map modifier analyzer and disenchantment estimator for Windows, Linux and macOS.
</p>

<p align="center">
  <a href="https://igorbabayan.github.io/exile-lens/"><img src="https://img.shields.io/badge/Website-Exile%20Lens-E6AA75" alt="Official Exile Lens website"></a>
  <a href="https://github.com/IgorBabayan/exile-lens/releases/latest"><img src="https://img.shields.io/github/v/release/IgorBabayan/exile-lens?color=c77e64" alt="Latest release"></a>
  <img src="https://img.shields.io/badge/.NET-10-512BD4" alt=".NET 10">
  <img src="https://img.shields.io/badge/UI-Avalonia-8B44AC" alt="Avalonia">
  <img src="https://img.shields.io/badge/platform-Windows%20%7C%20Linux%20%7C%20macOS-555555" alt="Platforms">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT license"></a>
</p>

<p align="center">
  <a href="https://igorbabayan.github.io/exile-lens/"><strong>Official Website</strong></a> ·
  <a href="https://github.com/IgorBabayan/exile-lens/releases/latest"><strong>Download</strong></a> ·
  <a href="#features">Features</a> ·
  <a href="#screenshots">Screenshots</a> ·
  <a href="https://github.com/IgorBabayan/exile-lens/issues">Report an issue</a>
</p>

<p align="center">
  <a href="https://github.com/IgorBabayan/game-dock"><img src="https://img.shields.io/badge/Download%20via-GameDock-C77E64?style=for-the-badge" alt="Download Exile Lens via GameDock"></a>
</p>

![Exile Lens dashboard for Path of Exile and Path of Exile 2](docs/screenshots/overview.png)

## About

Exile Lens is a performance-focused, cross-platform desktop companion for Path of Exile (PoE) and Path of Exile 2 (PoE 2). It provides quick access to market prices, build-specific map warnings and estimated disenchantment rewards without constantly switching between the game and a browser.

For players looking for an open-source alternative to tools such as Awakened PoE Trade or PoE Overlay, Exile Lens combines in-game price checking, map modifier analysis and reward estimation in a single application.

Built with C# and Avalonia on .NET 10, it prioritizes responsiveness, efficient resource usage and a consistent, warm dark interface across platforms.

Visit the [official Exile Lens website](https://igorbabayan.github.io/exile-lens/) for an overview and download links.

## Features

### In-game price checking

- Hover over an item and press `Ctrl+D` to open a price-check overlay near the cursor.
- View estimated market value, matching listings and confidence indicators.
- Inspect seller names, listing prices and listing age.
- Refine search filters and switch between all and online sellers.
- Open matching results on the official trade website.
- Use league-specific currency exchange rates from poe.ninja.
- Paste item text manually into the desktop application.

<p align="center"><img src="docs/screenshots/price-overlay.png" width="440" alt="Path of Exile in-game item price-check overlay"></p>

Market estimates represent asking prices, not completed transactions.

### Map modifier analysis

Press `Alt+D` to analyze a map or waystone against your selected build profile.

| Classification | Meaning |
| --- | --- |
| 🟢 Safe | Suitable for your build |
| 🟡 Warning | Requires additional attention |
| 🔴 Dangerous | May be unsuitable for your build |
| ⚪ Unclassified | Not yet evaluated |

- Create separate profiles for different games and builds.
- Search and filter modifiers by category and severity.
- Classify modifiers individually or in bulk.
- Define dangerous combinations and escalate when multiple warnings appear together.
- Duplicate, rename, import and export profiles.
- Automatically record newly encountered modifiers as unclassified.

### Disenchantment, salvage and vendor estimates

Compare potential market value with alternative rewards before deciding what to do with an item.

- Path of Exile: Thaumaturgic Dust and supported single-item vendor recipes.
- Path of Exile 2: disenchantment shards and salvage rewards.
- Estimated currency values using available exchange rates.
- Suggested action based on the estimated alternatives.

All actions remain under the player's control. Exile Lens does not sell, salvage or disenchant items automatically.

### History and customization

- Search previous price checks and map analyses.
- Review item details, league, estimated value and timestamps.
- Configure history retention.
- Select leagues independently for each game or follow the current trade league automatically.
- Customize per-game shortcuts, overlay opacity, position, animations and closing behavior.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| `Ctrl+D` | Check the hovered item's price |
| `Alt+D` | Analyze map modifiers |
| `Esc` | Close the overlay |

These are the default bindings. Shortcuts can be customized in Settings and are intended to activate only while the game is focused.

## Download and installation

Choose either direct downloads or GameDock, the companion launcher for our gaming utilities.

<p align="center">
  <a href="https://github.com/IgorBabayan/exile-lens/releases/latest"><img src="https://img.shields.io/badge/Download-Latest%20Release-C77E64?style=for-the-badge" alt="Download Exile Lens latest release"></a>
  <a href="https://github.com/IgorBabayan/game-dock"><img src="https://img.shields.io/badge/Download%20via-GameDock-E6AA75?style=for-the-badge" alt="Get Exile Lens through GameDock"></a>
</p>

### Option 1 — Direct download

Download the appropriate package from the [latest GitHub release](https://github.com/IgorBabayan/exile-lens/releases/latest).

| Platform | Architecture | Packages |
| --- | --- | --- |
| Windows | x64 | Setup `.exe`, portable `.zip` |
| Linux | x64 | `.AppImage`, `.tar.gz` |
| macOS | Apple Silicon and Intel | `.dmg`, `.zip` |

**Windows:** Run the installer or extract the portable archive and launch Exile Lens.

**Linux:** Make the AppImage executable, then launch it:

```bash
chmod +x ExileLens-*-linux-x64.AppImage
./ExileLens-*-linux-x64.AppImage
```

**macOS:** Open the DMG or extract the ZIP and move the application to Applications. The ad-hoc signed application may require right-click → Open on first launch. Grant Accessibility permission for keyboard shortcuts.

### Option 2 — Download via GameDock

[GameDock](https://github.com/IgorBabayan/game-dock) is a dedicated launcher for gaming utilities. Visit its repository for downloads and setup instructions. If Exile Lens is available in your GameDock catalog, select it to install and launch it from the launcher.

### Platform compatibility

For best overlay compatibility, use windowed or borderless fullscreen mode. Linux Wayland support depends on XWayland and compositor capabilities; native Wayland has limitations. On macOS, overlays cannot appear over native fullscreen Spaces.

See [platform support and limitations](docs/PLATFORM-SUPPORT.md) for details.

## Screenshots

### Overview
Game status, currency rates, shortcuts and recent activity.

![Exile Lens overview dashboard](docs/screenshots/overview.png)

### Price Check
Manual item inspection through copied item text.

![Path of Exile item price checker and trade listings](docs/screenshots/price-check.png)

### Map Modifiers
Build profiles, severity classifications and dangerous combinations.

![PoE map modifier analyzer and build profiles](docs/screenshots/map-modifiers.png)

### Disenchantment
Reward rules, currency valuation and preferences.

![PoE 2 disenchantment and salvage reward estimator](docs/screenshots/disenchantment.png)

### History
Searchable price and map check records.

![Exile Lens price check and map analysis history](docs/screenshots/history.png)

### Settings
Overlay appearance, league selection and keyboard shortcuts.

![Exile Lens overlay and keyboard shortcut settings](docs/screenshots/settings.png)

## Frequently asked questions

### Does Exile Lens support both PoE and PoE 2?

Yes. Exile Lens supports Path of Exile and Path of Exile 2, with game-specific parsing, league selection and reward rules.

### Is Exile Lens free and open source?

Yes. Exile Lens is distributed under the MIT License, and its source code is available in this repository.

### Can I use Exile Lens on Linux or macOS?

Yes. Packages are provided for Windows, Linux and macOS. Overlay behavior varies by operating system and display environment; see the [platform support documentation](docs/PLATFORM-SUPPORT.md).

### Can Exile Lens check dangerous map modifiers?

Yes. Use the map modifier analyzer to classify modifiers by severity and define dangerous combinations for your build.

### Does Exile Lens automate gameplay or trading?

No. It provides information in response to user actions and does not automate gameplay, trades or item disposal.

## Technology

| Component | Technology |
| --- | --- |
| Language | C# |
| Runtime | .NET 10 |
| Desktop UI | Avalonia UI |
| Market data | Official Path of Exile trade website endpoints |
| Currency rates | poe.ninja |
| Distribution | GitHub Releases / GitHub Actions |

The project separates game-specific parsing and reward rules, application logic, infrastructure, UI and platform-specific integrations. It includes caching, request deduplication, cancellation and rate-limit handling to keep interactions responsive.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0), then run:

```bash
git clone https://github.com/IgorBabayan/exile-lens.git
cd exile-lens
dotnet restore ExileLens.slnx
dotnet build ExileLens.slnx -c Release
dotnet test ExileLens.slnx -c Release
dotnet run --project src/ExileLens.App
```

Additional documentation:

- [Architecture](docs/ARCHITECTURE.md)
- [Data sources and rate limits](docs/DATA-SOURCES.md)
- [Platform support](docs/PLATFORM-SUPPORT.md)
- [Implementation status](docs/IMPLEMENTATION-STATUS.md)

## Game interaction and third-party policy

Exile Lens uses the game's built-in item-copy functionality in response to a user-initiated shortcut. It does not read game memory, inject code, modify game files, intercept network packets or automate gameplay or trading.

Trade requests are read-only and respect rate limits. Grinding Gear Games does not certify third-party tools; players should review the [third-party tool policy](https://www.pathofexile.com/forum/view-thread/2077975).

## Contributing

Bug reports, feature requests and pull requests are welcome. When reporting a problem, include your operating system, game version, application version and steps to reproduce it. Remove private information from copied item text or logs before sharing.

[Open an issue](https://github.com/IgorBabayan/exile-lens/issues)

If Exile Lens is useful to you, consider starring this repository or sharing its [official website](https://igorbabayan.github.io/exile-lens/) with other Path of Exile players.

## Project links

- [Official website](https://igorbabayan.github.io/exile-lens/)
- [Latest release](https://github.com/IgorBabayan/exile-lens/releases/latest)
- [GameDock launcher](https://github.com/IgorBabayan/game-dock)
- [Issues and feature requests](https://github.com/IgorBabayan/exile-lens/issues)

## Credits and license

- [Grinding Gear Games](https://www.grindinggear.com/) — Path of Exile and its trade service.
- [poe.ninja](https://poe.ninja/) — economy and currency data.
- [poe.re](https://poe.re/) — Path of Exile map modifier catalog data.
- [Avalonia UI](https://avaloniaui.net/) — cross-platform desktop framework.

Exile Lens is distributed under the [MIT License](LICENSE).

Exile Lens is an independent community project and is not affiliated with or endorsed by Grinding Gear Games. Path of Exile and Path of Exile 2 belong to their respective rights holders.
