# Hi3Helper.Plugin.NeteaseGames

[中文说明](README.zh-CN.md)

Standalone **NetEase Games** plugins for [Collapse Launcher](https://github.com/CollapseLauncher/Collapse), built with a **shared publisher Core + one thin NativeAOT plugin per game** architecture.

No official NetEase `PCLauncher` installation is required — fresh installation, full-tier incremental updates, repair, integrity verification, and direct game launch all run natively inside Collapse.

## Supported Games

| Game | Plugin DLL | Region | Capabilities |
|---|---|---|---|
| **Sea of Remnants** (*遗忘之海*) | `SoR.dll` | Mainland China | Auto-Detection · Fresh Install · Native Incremental Update (Engine + Delta + Base + Shader) · Repair · Direct Launch · News / Carousel / Social · Native Settings · 5-Language UI · Integrity Exports |

## Features

- **Pure-Plugin Fresh Installation**
  - Downloads and assembles all four NetEase Messiah storage tiers (`Engine` mini-pack, `Patch*.mpk` base shards, `ResourceExA*.mpk` shader shards, and `mpk_script` / `mpk_medium` / `mpk_indep` delta shards) directly from official CDNs.
  - Generates vendor-compatible SQLite 3 indexes (`Patch.mpkinfo`, `ResourceExA.patchinfo`) with a zero-dependency pure-C# B-tree writer, binary v4 `ResourceExA.mpkinfo` with MD5 trailer, and complete vendor bookkeeping (`pkgversion`, `pkgcheck`, `latest_engine_ver`, `gameversion`, `versiondata.json`, `patchmd5_windows64_normal.txt`).
  - Boots straight into the game with zero extra in-game re-downloads or repair prompts.
- **Full-Tier Native Incremental Updates**
  - **Engine (`mini_pack`) updates**: Diffs against local `Engine\md5_engine.txt` by 64-bit content hash and size (catching same-size binary/index changes such as `Built.version`, `dump.config`, `Resources.mpkinfo`, `ResourceExA/B.mpk`, and engine DLLs) and refreshes all engine-derived bookkeeping.
  - **Delta MPK updates**: Replaces changed delta shards/indexes and validates shard layout bounds.
  - **Base & Shader tier incremental patching**: Diffs local `Patch.mpkinfo` and `ResourceExA.patchinfo` against remote manifests, downloads only the minimal set of changed `big_common` / `big_shader` chunks, slices and appends changed resources onto tail shards without mutating previously committed ranges, and atomically replaces the indexes.
- **Direct Launch & Session Handoff**
  - Launches `Engine\Binaries\Win64Release\ywzh.exe` directly with the official launch contract, tracks both `ywzh.exe` and `ywzh_.exe`, and optionally injects DPAPI-encrypted UniSDK session tokens cleanly scoped to process spawn.
- **Hardened Download & UI Pipeline**
  - Integrates with Collapse `v0.1.7.0` ABI (`Update1`–`Update7`): single-focus FIFO per-file progress ring serialization (`NeteaseGamesPerFileProgressTracker`), global `SpeedLimiterService` throttling, strict HTTP 206 `Content-Range` validation, 512 MiB disk-space pre-flight checks, and cross-process directory locks.
  - Native `GameSettingsPage` (DX12/DX11 backend, PSO precache, stored session toggle, download concurrency 1–8, custom background) with zero-reflection 5-language localization (`zh-CN`, `zh-TW`, `en-US`, `ja-JP`, `ko-KR`).
  - Exposes `CheckGameIntegrity` and `RepairGame` native exports with atomic JSON report output.

## Installing in Collapse Launcher

1. Download the latest `SoR_<version>_API-0.1.7.0_<date>.zip` from [GitHub Releases](https://github.com/Vohrt/Hi3Helper.Plugin.NeteaseGames/releases).
2. Import the plugin package in Collapse Launcher's Plugin Manager and restart Collapse.
3. Subsequent updates are delivered automatically via the `release` auto-update branch (`SoR/manifest.json`).

## Repository Layout

```text
Hi3Helper.NeteaseGames.Core/    Reusable NetEase protocol, downloader, assembler, incremental patcher,
                                launcher, media/news, native settings, localization, and integrity core
Hi3Helper.Plugin.SoR/           Thin Sea of Remnants plugin (SoR.dll + embedded icon/poster + publish profiles)
Hi3Helper.NeteaseGames.Tests/   xUnit v3 unit & integration test suite (304 tests)
Hi3Helper.Plugin.Core/          Upstream Collapse Plugin ABI submodule (v0.1.7.0, read-only)
Directory.Build.targets         Submodule version isolation + compile-time PluginVersion.g.cs generation
CompileAOTAndShip.bat           One-command local NativeAOT publish, indexing, and gate verification
scripts/                        PE32+ package gate & live COM vtable ABI smoke test scripts
tools/Indexer.exe               Official Collapse PluginPackerAndIndexer v1.3.0 (.NET 11)
docs/
  ARCHITECTURE.md               Plugin layering, 4-tier storage model, install/update pipelines & ABI gates
  PROTOCOL.md                   Verified NetEase h74 / Messiah CDN, manifest, index & launch specification
```

## Documentation

- [Architecture Overview](docs/ARCHITECTURE.md) — Core/plugin structure, fresh install & native incremental update pipelines, progress/download hardening, and COM ABI baseline.
- [NetEase Protocol Reference](docs/PROTOCOL.md) — Endpoints, URL signing, `HEX_` envelope, manifest formats, binary v1/v4 & SQLite `*.mpkinfo` schemas, bookkeeping files, and launch contract.

## Build, Test & Package

**Prerequisites**: `.NET 11 SDK`, Visual Studio 2022/2026 C++ Desktop Workload (`link.exe` for NativeAOT), Windows x64.

```powershell
# 1. Managed builds across all configurations (0 errors, 0 warnings)
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Debug
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Release
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c ReleaseNoReflection

# 2. Run the full xUnit v3 test suite
dotnet build Hi3Helper.NeteaseGames.Tests\Hi3Helper.NeteaseGames.Tests.csproj -c Release -p:Platform=x64
dotnet exec Hi3Helper.NeteaseGames.Tests\bin\x64\Release\net11.0\win-x64\Hi3Helper.NeteaseGames.Tests.dll

# 3. One-command local NativeAOT publish + Indexer + Package & COM ABI gates
.\CompileAOTAndShip.bat 1 2

# 4. Manual NativeAOT publish (always pass /p:PluginVersion=..., never global /p:Version=... or --no-restore)
dotnet publish Hi3Helper.Plugin.SoR\Hi3Helper.Plugin.SoR.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.2.0 -o .\publish_output
.\tools\Indexer.exe .\publish_output
.\scripts\Test-NeteaseGamesPackage.ps1 -PublishDir .\publish_output -Game SoR -ExpectedPluginVersion 1.2.0
.\scripts\Test-NeteaseGamesNativePlugin.ps1 -DllPath .\publish_output\SoR.dll -Game SoR -ExpectedPluginVersion 1.2.0
```

## Release Pipeline

Trigger [`.github/workflows/release.yml`](.github/workflows/release.yml) via `workflow_dispatch` (`game`, `version`, `publish_profile`, `prerelease`):

1. Builds and executes the full unit test suite;
2. Publishes NativeAOT with `/p:PluginVersion=<version>`, strips PDBs for non-Debug profiles, and packs via `tools/Indexer.exe`;
3. Enforces PE32+ NativeAOT (zero CLR header), manifest MD5, and live COM vtable ABI smoke tests (including 5-language switching, settings JSON, and integrity exports);
4. Publishes GitHub Release (`SoR@v<version>`) and updates `SoR/` on the `release` auto-update branch.

## Adding Another NetEase Game

Each game is a thin project referencing `Hi3Helper.NeteaseGames.Core`:

1. Create `Hi3Helper.Plugin.<ShortName>/` with `AssemblyName = <ShortName>`, embedded `icon.png` / `poster.jpg`, preset config, `Exports*.cs`, and `SelfUpdate.cs`.
2. Add the game entry to `.github/workflows/release.yml` and `CompileAOTAndShip.bat`.

## Security & Privacy

- TLS certificate validation is never disabled (`NeteaseGamesHttp.CreateClient`).
- Optional saved UniSDK tokens (`session.dat`) are protected with Windows DPAPI (`CurrentUser`) and injected only briefly around game process creation.
- All remote manifest target paths are validated against path traversal (`ResolveTargetPath`) before touching disk.
- Uninstallation verifies the game executable exists, acquires the cross-process directory lock, confirms no game process is running, and removes only managed paths.

## License

[MIT](LICENSE)
