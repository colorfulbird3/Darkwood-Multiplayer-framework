# Darkwood Multiplayer Framework

**作者 / Author** · [colorfulbird3](https://github.com/colorfulbird3)

A multiplayer framework experiment for Darkwood.

The [0.8.9.4-pre.2 prerelease](RELEASE-NOTES-0.8.9.4-pre.2.md) updates shared padlocks and reconnecting after visiting side areas. It includes [revival and group entry from pre.1](RELEASE-NOTES-0.8.9.4-pre.1.md). Everyone in the session needs the same build.

## What it does

- Host / client multiplayer over TCP (Telepathy)
- Player synchronization (15 Hz poses, interpolation)
- Save and world snapshot transfer (SHA-256 chunked)
- Runtime entity replication (loot containers, dropped items, night event enemies)
- Shared container / inventory sync with optimistic revision checks
- Downed players stay in place while a teammate holds F nearby for seven seconds. Health and stamina each return to 10% of maximum health.
- For group entry, every connected player must interact at the same entrance. The count at the top of the screen shows how many players are ready. Cooking alone does not trigger a dream.

## Current limitations

- Real two-machine testing is still incomplete.
- Some runtime entities still rely on tolerant snapshot handling.
- Transport is TCP only for now.
- No wire compatibility: host and client must run the same version.
- The codebase is still being reorganized.

## Installation

Close the game. Download the installer ZIP for the chosen version from [Releases](https://github.com/colorfulbird3/Darkwood-Multiplayer-framework/releases). Extract the entire archive to a separate folder and run **安装.bat**. Select the game directory that contains **Darkwood.exe** when prompted. Everyone must use the same ZIP.

Hotkeys:

| Key | Action |
|---|---|
| F6 | multiplayer panel |
| F1 | host |
| F2 | join |
| F3 | stop |
| Hold F | revive a downed teammate nearby |

Host and client need the same version. Steam online required (saves carry achievement data).

## Development

BepInEx 5 · Harmony · Telepathy · .NET / C# (net472 / netstandard2.0)

Building needs a local Darkwood install: the projects reference `Darkwood_Data/Managed/` assemblies, so clone the repo inside the game directory (e.g. `.../steamapps/common/Darkwood/Darkwood Multiplayer framework`).

```
dotnet build '.\src\DarkwoodMultiplayerFramework.sln' -c Release -m:1 -p:MSBuildEnableWorkloadResolver=false
dotnet test '.\tests\DarkwoodMultiplayerFramework.UnitTests\DarkwoodMultiplayerFramework.UnitTests.csproj'
```

See each version’s release notes for test results. The in-game loopback test covers handshake → save transfer → snapshot → READY.

See `docs/` for architecture notes and problem write-ups. See `CONTRIBUTING.md` for development rules.

## License

MIT. Third-party notices in `THIRD-PARTY-NOTICES.md`.
