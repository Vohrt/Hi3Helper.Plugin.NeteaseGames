# Hi3Helper.Plugin.NeteaseGames — Engineering Handbook

Collapse Launcher plugins for **NetEase Games** (`.NET 11` NativeAOT, `Hi3Helper.Plugin.Core` ABI `v0.1.7.0`): **one reusable publisher Core (`NeteaseGames.Core`) + one thin standalone plugin per game (`SoR.dll`)**.

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for system design and [docs/PROTOCOL.md](docs/PROTOCOL.md) for the verified NetEase `h74` / Messiah protocol specification.

## Repository Layout

| Path | Responsibility |
|---|---|
| `Hi3Helper.NeteaseGames.Core/` | Shared NetEase protocol, downloader, fresh-install assembler, incremental base/shader patcher, direct launcher, media/news, native settings, 5-language localization, integrity & repair |
| `Hi3Helper.Plugin.SoR/` | Thin *Sea of Remnants* plugin (`AssemblyName = SoR`, 6 NativeAOT publish profiles) |
| `Hi3Helper.NeteaseGames.Tests/` | xUnit v3 unit & integration test suite |
| `Hi3Helper.Plugin.Core/` | Upstream Collapse ABI submodule (`v0.1.7.0` @ `3a0b77d`, **read-only**) |
| `Directory.Build.targets` | Prevents global `Version*` leakage into submodules; generates compile-time `PluginVersion.g.cs` from `/p:PluginVersion=...` |
| `CompileAOTAndShip.bat` | Local NativeAOT publish + `tools\Indexer.exe` + package/COM ABI gates |
| `scripts/Test-NeteaseGames*.ps1` | PE32+ (zero CLR header) package gate & native COM vtable ABI smoke test |
| `tools/Indexer.exe` | Official `CollapseLauncher/PluginPackerAndIndexer` v1.3.0 (`.NET 11`) |

## Build, Test & Release

```powershell
# 1. Managed builds across all configurations (must be 0 errors, 0 warnings)
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Debug
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c Release
dotnet build Hi3Helper.Plugin.NeteaseGames.slnx -c ReleaseNoReflection

# 2. Unit tests (xUnit v3 Microsoft.Testing.Platform)
dotnet build Hi3Helper.NeteaseGames.Tests\Hi3Helper.NeteaseGames.Tests.csproj -c Release -p:Platform=x64
dotnet exec Hi3Helper.NeteaseGames.Tests\bin\x64\Release\net11.0\win-x64\Hi3Helper.NeteaseGames.Tests.dll

# 3. NativeAOT publish + Indexer + Gates (NEVER pass global /p:Version=... or --no-restore)
dotnet publish Hi3Helper.Plugin.SoR\Hi3Helper.Plugin.SoR.csproj -c Release -r win-x64 /p:PublishProfile=ReleasePublish-O2 /p:PluginVersion=1.2.0 -o .\publish_output
.\tools\Indexer.exe .\publish_output
.\scripts\Test-NeteaseGamesPackage.ps1 -PublishDir .\publish_output -Game SoR -ExpectedPluginVersion 1.2.0
.\scripts\Test-NeteaseGamesNativePlugin.ps1 -DllPath .\publish_output\SoR.dll -Game SoR -ExpectedPluginVersion 1.2.0
```

Release via GitHub Actions `release.yml` (`workflow_dispatch` with `game`, `version`, `publish_profile`, `prerelease`). Always ensure `Hi3Helper.Plugin.Core` stays clean (`git -C Hi3Helper.Plugin.Core checkout -- packages.lock.json` if touched by local publish).

## Non-Negotiable Design Invariants

1. **Submodule isolation & NativeAOT pitfalls**:
   - Never modify `Hi3Helper.Plugin.Core`.
   - Always pass `/p:PluginVersion=...` (never global `/p:Version=...`, which corrupts `PluginStandardVersion = 0.1.7.0`).
   - Never pass `--no-restore` to `dotnet publish` (causes silent fallback to a managed IL DLL; caught by `Test-NeteaseGamesPackage.ps1`).
   - Non-Debug publishes must strip `*.pdb` before running `tools/Indexer.exe`.
2. **Version dimensions & update detection**:
   - `CurrentGameVersion` / `ApiGameVersion` track the **patch version** (`patchmd5` line 3), never `pkgversion` (the engine/base package counter).
   - `NeteaseGamesGameManager.HasUpdate` returns `true` when `IsInstalled && (HasEngineUpdate || (ApiGameVersion != GameVersion.Empty && CurrentGameVersion != ApiGameVersion))` so engine-only mini-pack updates still trigger Collapse's Update button.
   - `patchmd5_windows64_normal.txt` MUST preserve the **empty 5th line** (`{contentVersion}\n{hash}\n0\n{version}\n\n{body}`) and leave the JSON body verbatim when `ReadPatchMd5Version(manifest) == version` (preserving distinct `@private_script_version@` values).
3. **Engine payload updates**:
   - Engine payload lives on `h74.gdl.netease.com` and requires `key1`/`key2` URL signing; `used_del_dir\mpk_res\*` entries are real files placed at the **game root** (`NeteaseGamesEnginePatcher.ResolveTargetPath`), not deletions.
   - Engine updates MUST diff against local `Engine\md5_engine.txt` by **both 64-bit hash and size** (`NeedsEngineFileDownload`), because files like `Built.version`, `dump.config`, `Resources.mpkinfo`, `ResourceExA/B.mpk`, and DLLs frequently change content while keeping identical byte lengths.
   - After an engine update, `NeteaseGamesLocalState.RefreshEngineUpdateBookkeeping` refreshes `pkgversion`, `pkgcheck`, `latest_engine_ver`, `gameversion`, and both `versiondata.json` copies.
4. **Base & Shader shard tiers (fresh install & native incremental update)**:
   - Both `Patch.mpkinfo` and `ResourceExA.patchinfo` use table `info0` with `INFO_ISDIR = 1` (`value[18] = 1`) on direct-parent directory rows, and NO `meta["status"]` key on `ResourceExA.patchinfo`.
   - `ResourceExA.mpkinfo` (binary v4 with 16-byte MD5 trailer) MUST be written alongside `ResourceExA.patchinfo`.
   - Chunk directory selection (`NeteaseGamesIncrementalPatcher.BuildChunkProviderMap`): a chunk is served by `big_{@base_version@}` only when its `(size, hash, paths)` all match the base manifest; any added or modified chunk (including same-size hash changes) is served by `big_{contentVersion}` (with automatic cross-directory fallback on 404).
   - Incremental base/shader updates read local SQLite rows via `NeteaseGamesBaseIndex.ReadRows` (failing closed on active `-wal` or overflow pages), download all needed chunks to staging before mutating any shard, append slices strictly past previously committed shard ends (`ShardEnds[maxShard]`), and atomically swap index files before committing `patchmd5_windows64_normal.txt`.
   - `Patch.mpkinfo` `meta["extra_mpkinfo_families"]` must always enumerate all delta packages from `RemotePatchList.Packages.Keys`.
5. **Delta tier validation**:
   - Shard marker is `ParseShardIndex(name) * 2` (e.g. `Patch2500.mpk` → `5000`), never section ordinal.
   - Layout consistency checks `diskLength >= indexPayloadEnd` (lower bound, tolerating vendor tail padding).
   - `patchlist_windows64_normal.txt` and `shadercachelist_dx12.txt` are refreshed whenever `ContentVersion` or `ShaderCacheListMd5` advances.
6. **Commit ordering, progress, and safety**:
   - Single `NeteaseGamesDownloadPlan` drives `GetGameSizeAsync`, `GetGameDownloadedSizeAsync`, disk-space pre-check (`NeteaseGamesDownloadSpace`), and download progress (`NeteaseGamesProgressTracker`).
   - All concurrent transfers serialize inner-ring reports through `NeteaseGamesPerFileProgressTracker` (single-focus FIFO, lock-free callback invocation).
   - Commit order: base/shader incremental shards & indexes → delta packages → delta indexes → loose/engine/side files → engine bookkeeping → `patchmd5_windows64_normal.txt` (single commit point).
   - Zone/profile keys (`GameName`, `ZoneName`, `ProfileName`) must remain language-independent English constants; `GetBackgroundEntries` / `GetCarouselEntries` must return URLs or base64, never local file paths.
   - Direct launch contract: `Engine\Binaries\Win64Release\ywzh.exe` with working directory set to the exe folder, `UseShellExecute + runas`, tracking both `ywzh.exe` and `ywzh_.exe`; never pass `--fs-*` or `--takeover`.
   - Never disable TLS validation; encrypt saved UniSDK session state with DPAPI (`CurrentUser`); validate every remote path with `ResolveTargetPath`; guard uninstall with `IsGameDirectory`, directory lock, and running-process checks.
