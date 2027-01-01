# KSA Reprogrammed

An unofficial fan mod that brings a Kerbal Space Program (KSP) style career mode to Kitten Space Agency (KSA): science,
a tech tree, contracts, crew management, a space center, a vehicle editor, and the Kerbol system. KSA's native engine,
physics, power, and save systems remain in charge; this mod layers campaign state, parts, and screens on top.

This repository is source-available so you can inspect and audit the code. It is **not** open source - see
[LICENSE.txt](LICENSE.txt) for what is permitted. To play, install a published release; building this repository alone
does not produce a playable package.

AI tools helped write this code; the author directs, edits, reviews, and tests it.

## Repository layout

```text
src/Reprogrammed/      StarMap entry point: starts the four modules and points KSA to the mod's content directory
src/Campaign.Core/     Pure career rules and immutable state (no KSA references; unit-tested)
src/Campaign.Ksa/      KSA integration layer for the career system
src/Vab.Core/          Pure editor logic: search, filters, sorting, subcategory grouping, and size tags
src/Vab.Ksa/           Vehicle editor and space center (independent of the career and exported parts)
src/KSAMainMenu/       Title screen, new-game setup, and first-start export screen (fork of ghost225's KSAMainMenu)
src/RealAtmospheres/   Atmosphere and sky shader patches (fork of Brimfyr's Real Atmospheres)
src/Shared/            Shared helpers compiled into multiple modules
tests/                 Unit tests for Campaign.Core and Vab.Core
content/               Mod data files in KSA's native layout: rules, tech tree, contracts, crew, and resources
```

The mod's install directory is treated as read-only so mod managers can safely share or overwrite it on update.
All runtime data and user settings live in a `KSA-Reprogrammed` folder next to KSA's `saves` directory
(`src/Shared/ModFolders.cs`):

```text
content/    Active content loaded by KSA (shipped content overlaid with the player's local export)
export/     Assets exported from the player's KSP install and fetched KSP mods
settings/   Per-module configuration files (modules.json can disable individual modules)
logs/       Diagnostic logs for bug reports
cache/      Regenerable caches
```

All writes to native KSA vessel state go through `NativeCircuit.Draw` on the worker owning that vessel's step; all
campaign state transitions run at a single main-thread point after KSA applies a physics step.

The editor reads part metadata from `part-info.json` files (title, description, subcategory and sort order, sizes, tags,
mass, cost, tech node, and stats), which any mod can ship. To create custom milestones, see the
[customization guide](content/examples/milestones/README.md).

## What is not in this repository

- **KSP files:** No KSP code, textures, models, or audio are included. On first launch, the export tools read the
  player's own KSP installation and convert assets into a local folder on their machine. Gameplay identifiers and
  balancing figures needed for career progression (such as part IDs, costs, and payouts) are included here.
- **Export tools:** Their source is included in every release package under its `tools` directory.
- **Release packaging and test scripts:** Private build, packaging, and test-automation scripts stay outside this repo.

See [NOTICES.txt](NOTICES.txt) for third-party attributions and licenses.

## Building from source

The core rules and unit tests require only the .NET 10 SDK:

```text
dotnet test tests/Campaign.Core.Tests
dotnet test tests/Vab.Core.Tests
```

Building the full solution also requires your own copy of KSA (build 2026.12.16.6121) and the StarMap 0.5.4 mod loader:

1. Extract a [StarMap release](https://github.com/StarMapLoader/StarMap/releases) into `.local/loader`.
2. Set the `KSA_PATH` environment variable to the directory containing `KSA.dll`.
3. Run `dotnet build KSA-Reprogrammed.slnx`.

## License and trademarks

The [KSA Reprogrammed Source-Available License 1.0](LICENSE.txt) lets you read, build, and modify the code for
personal use. All other rights are reserved except as expressly granted in the license.

The two forked modules (`src/KSAMainMenu` and `src/RealAtmospheres`) remain under the MIT licenses included in
their directories. Files from `src/Shared` compiled into those modules remain under the project's own license.

This is an unofficial fan mod. It is not made, endorsed, or supported by the owners of Kerbal Space Program or by
RocketWerkz. Both game names are trademarks of their respective owners.
