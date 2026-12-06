# Hi3Helper.Plugin.NeteaseGames

[中文说明](README.zh-CN.md)

Collapse Launcher plugins for **NetEase Games** (Messiah engine / `HEX_` manifest / `mpk` shard protocol): **one reusable publisher Core + one thin standalone plugin per game**.

> Each game ships as its own NativeAOT DLL, release `.zip`, and auto-update directory on the `release` branch, so players only install the games they actually play.

## Supported Games

| Game | Assembly / ID | Project | Capabilities |
|---|---|---|---|
| **Sea of Remnants** (*遗忘之海*) | **`SoR.dll`** | `Hi3Helper.Plugin.SoR` | Auto-detection · Fresh Install · Delta Update · Repair · Direct Launch · News / Carousel / Social · Native Settings · Integrity Check (`CheckGameIntegrity` / `RepairGame`) |

## Platform & API Baseline

- **Runtime**: `.NET 11` NativeAOT (`win-x64`)
- **Collapse Plugin ABI**: `Hi3Helper.Plugin.Core` `v0.1.7.0` (`Update1`–`Update7`: per-file progress callback, global speed limiter, native `GameSettingsPage`, dynamic 5-language localization via `SharedStatic.PluginLocaleCode`, module path helpers)
- **Self-Update Isolation**: `Directory.Build.targets` injects compile-time `PluginVersion.g.cs` via `/p:PluginVersion=...` without ever overwriting `PluginStandardVersion` (`0.1.7.0`)

## Highlights

- **Pure-Plugin Fresh Install (Live S2 `6929327` Verified)**: Assembles both base (`Patch*.mpk`) and shader (`ResourceExA*.mpk`) shard tiers directly from `big_common` / `big_shader`, writes SQLite indexes with `INFO_ISDIR=1` and clean `ResourceExA.patchinfo`, generates binary v4 `ResourceExA.mpkinfo` with MD5 trailer, and derives all vendor bookkeeping (`pkgversion`, `pkgcheck`, `latest_engine_ver`, `fenbao_mode`, `patch_info`, `dxmode`, `cur_driver`, `gameversion`, dual `versiondata.json`, `patchmd5`) deterministically from downloaded engine payloads. Launching `ywzh.exe` directly enters the live login screen with **0 B re-downloaded**. See [docs/FRESH-INSTALL-VERIFIED-2026-12-06.md](docs/FRESH-INSTALL-VERIFIED-2026-12-06.md).
- **Hardened Download Pipeline**: Single-focus FIFO per-file progress serialization (`NeteaseGamesPerFileProgressTracker`), Collapse global `SpeedLimiterService` integration, strict HTTP 206 `Content-Range` validation, 512 MiB disk-space pre-flight check, and cross-process directory lock (`NeteaseGamesDownloadSpace`).
- **Native `GameSettingsPage` & 5-Language UI**: Zero-reflection localization (`zh-CN`, `zh-TW`, `en-US`, `ja-JP`, `ko-KR`) for plugin metadata, region metadata, settings page (DirectX 12/11 backend, PSO precache, UniSDK stored session toggle, download concurrency 1–8, custom background), and operational errors.
- **Native Integrity & Repair Exports**: Exposes `CheckGameIntegrity` and `RepairGame` (both PE exports and `TryGetApiExport`) with atomic JSON report output.

## Repository Layout

```text
Hi3Helper.NeteaseGames.Core/     Reusable NetEase protocol, downloader, assembler, launcher, settings & localization
Hi3Helper.Plugin.SoR/            Thin Sea of Remnants plugin (SoR.dll)
Hi3Helper.NeteaseGames.Tests/    xUnit v3 unit test suite
Hi3Helper.Plugin.Core/           Upstream Collapse Plugin ABI submodule (v0.1.7.0)
Directory.Build.targets          Submodule version isolation + compile-time PluginVersion.g.cs
CompileAOTAndShip.bat            One-command local NativeAOT build, Indexer packaging & verification gates
scripts/                         PE32+ package gate & real COM vtable ABI smoke test scripts
tools/Indexer.exe                Official Collapse PluginPackerAndIndexer v1.3.0 (.NET 11)
docs/                            Verified protocol notes & empirical verification logs
```

## Build & Verify

```powershell
# 1. Managed builds across all configurations (0 errors, 0 warnings)
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Debug
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Release
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c ReleaseNoReflection

# 2. Unit tests
dotnet build Hi3Helper.NeteaseGames.Tests\Hi3Helper.NeteaseGames.Tests.csproj -c Release -p:Platform=x64
dotnet exec Hi3Helper.NeteaseGames.Tests\bin\x64\Release\net11.0\win-x64\Hi3Helper.NeteaseGames.Tests.dll

# 3. One-command NativeAOT publish + Indexer + Package & COM ABI gates
.\CompileAOTAndShip.bat 1 2

# 4. Manual NativeAOT publish (always use /p:PluginVersion=..., never global /p:Version=... or --no-restore)
dotnet publish Hi3Helper.Plugin.SoR\Hi3Helper.Plugin.SoR.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.1.0
.\tools\Indexer.exe Hi3Helper.Plugin.SoR\publish\Release
.\scripts\Test-NeteaseGamesPackage.ps1 -PublishDir Hi3Helper.Plugin.SoR\publish\Release -Game SoR -ExpectedPluginVersion 1.1.0
.\scripts\Test-NeteaseGamesNativePlugin.ps1 -DllPath Hi3Helper.Plugin.SoR\publish\Release\SoR.dll -Game SoR -ExpectedPluginVersion 1.1.0
```

## Release

Trigger `.github/workflows/release.yml` via `workflow_dispatch` (`game`, `version`, `publish_profile`, `prerelease`):
1. Runs the full unit test suite;
2. Publishes NativeAOT with `/p:PluginVersion=<version>`, strips PDBs for non-Debug profiles, and packs via `tools/Indexer.exe`;
3. Runs PE32+ package gate and native COM ABI smoke test (including 5-language switching & settings/integrity checks);
4. Publishes GitHub Release (`SoR@v<version>`) and updates `SoR/` on the `release` auto-update CDN branch with `manifest.json` and every referenced asset.

## Security Practices

- TLS certificate validation is never disabled (`NeteaseGamesHttp.CreateClient`).
- Optional saved UniSDK tokens (`session.dat`) are encrypted with Windows DPAPI (`CurrentUser`) and injected only briefly around process spawn.
- Every remote manifest target path is validated against directory traversal before disk writes.
- Uninstallation deletes only verified managed files inside a confirmed game installation directory while holding the directory lock and verifying the game is not running.

## License

[MIT](LICENSE)
