# Architecture Overview

`Hi3Helper.Plugin.NeteaseGames` implements standalone **Collapse Launcher** plugins for NetEase Games titles running on the Messiah / NeoX engine (`HEX_` manifest envelope, `mpk` shard pools, `mini_pack` engine payloads).

## 1. Layering: Shared Publisher Core + Thin Per-Game Plugin

```text
Collapse Launcher (Host, Plugin ABI v0.1.7.0)
  └── Hi3Helper.Plugin.SoR  (NativeAOT DLL: SoR.dll)
        ├── Plugin.cs / SelfUpdate.cs / Exports*.cs
        ├── SeaOfRemnantsCnPresetConfig.cs
        ├── Assets/icon.png, Assets/poster.jpg
        └── Hi3Helper.NeteaseGames.Core (Assembly: NeteaseGames.Core)
              ├── Protocol & Crypto: Endpoints, Content, UrlSigner, Crypto, Manifests,
              │                      BigPatchList, ShaderCacheList, PackageIndex, BinaryMpkInfo,
              │                      BaseIndexReader, BaseIndexWriter, EnginePatcher, LocalState
              ├── Install & Update:  GameManager, GameInstaller, Downloader, DownloadSpace,
              │                      BaseLayoutPlanner, BaseAssembler, IncrementalPatcher, UpdateApplier
              ├── Progress & Safety: ProgressTracker, PerFileProgressTracker
              ├── Launch & Session:  GameLauncher, Session (DPAPI UniSDK env handoff)
              ├── UX & Integrity:    GameSettings, Localization (5 langs), LauncherApiMedia/News, GameIntegrity
              └── Hi3Helper.Plugin.Core (Read-only upstream submodule, v0.1.7.0)
```

Each game ships as an independent NativeAOT binary (`<Game>.dll`), release archive, and auto-update directory on the `release` branch, while sharing the full NetEase protocol, storage, download, launch, and UI implementation in `Hi3Helper.NeteaseGames.Core`.

## 2. Four-Tier Game Storage Model

A complete installation consists of four coordinated payload tiers plus vendor bookkeeping:

| Tier | On-Disk Location | Index / Manifest | CDN Source |
|---|---|---|---|
| **1. Engine (`mini_pack`)** | `Engine\*` + root `Resources*.mpk`, `ResourceExA/B.mpk`, `*.info` | `Engine\md5_engine.txt`, `Engine\Config\Built.version` | `h74.gdl.netease.com/loose_file/mini_pack_<ver>/` (signed) |
| **2. Base Shards** | `LocalData\Patch\Patch.mpk`, `Patch1..N.mpk` + 3 `mpkexclude` loose files | SQLite `LocalData\Patch\Patch.mpkinfo` (`info0` + `meta`) | `h74.gph.netease.com/big_<ver>/big_common/` |
| **3. Shader Shards** | `LocalData\Patch\ResourceExA.mpk`, `ResourceExA1..N.mpk` | SQLite `ResourceExA.patchinfo` + binary v4 `ResourceExA.mpkinfo` | `h74.gph.netease.com/big_<ver>/big_shader/` |
| **4. Delta Shards** | `LocalData\Patch\Patch1000..30xx.mpk` | Binary v1 `script.mpkinfo`, `s_file.mpkinfo`, `indep.mpkinfo` | `h74.gph.netease.com/<contentVer>/<section>/` |

## 3. Version Detection & Update State (`NeteaseGamesGameManager`)

- **Synchronous host queries** (`IsGameInstalled`, `GetCurrentGameVersion`, `IsGameHasUpdate`) never block on network I/O. Local state is lazily read from disk (`NeteaseGamesLocalState.Read`).
- **Startup remote probe** (`InitAsyncInternal`, bounded to 4.5s) fetches `OB_release_mini_pack_version.json` and `OB_patchmd5_windows64_normal.txt`.
- **Two orthogonal update triggers**:
  - **Patch version**: `CurrentGameVersion` (local `patchmd5` line 3) vs `ApiGameVersion` (remote `OB_patchmd5` line 3). Never compared against `pkgversion`, which tracks the engine/base package dimension.
  - **Engine version (`HasEngineUpdate`)**: local `Engine\Config\Built.version` vs remote `mini_pack.engine_version` / `current_version` (stripping client `_r0000_<rev>` tails via `EngineVersionsMatch`).
  - `HasUpdate` returns `true` when installed and **either** `HasEngineUpdate` is `true` **or** `CurrentGameVersion != ApiGameVersion`.

## 4. Fresh Install Pipeline (`NeteaseGamesPlanMode.Install`)

1. **Pre-flight planning (`BuildPlanAsync`)**:
   - Plans all `Engine` files + `Engine\md5_engine.txt` (extracting `pkgcheck` from `package_resource.info.1`).
   - Plans all delta shards (`mpk_script` / `mpk_medium` / `mpk_indep`), delta v1 indexes, `shadercachelist_dx12.txt`, and `patchlist_windows64_normal.txt`.
   - Plans Base assembly (`NeteaseGamesBaseLayoutPlanner.Plan` at 500 MiB shard capacity) and Shader assembly from `big_{contentVersion}` (authoritative) + `big_{@base_version@}` (unchanged chunks), keeping `mpkexclude` standalone files as `BaseFile` items.
   - Pre-flight gate `CanCommitFreshInstall` requires all manifests, assemblies, `pkgcheck`, and `latest_engine_ver` before any download begins.
2. **Execution (`RunInternalAsync`)**:
   - Acquires cross-process directory lock and verifies free disk space (+512 MiB reserve).
   - Assembles Base shards (`NeteaseGamesBaseAssembler.AssembleAsync`, resumable on exact chunk boundaries) and atomically writes `Patch.mpkinfo` (with `INFO_ISDIR = 1` directory rows, `max_index`, and `extra_mpkinfo_families`).
   - Assembles Shader shards and atomically writes both `ResourceExA.patchinfo` (clean `max_index` only, no `status` row) and binary v4 `ResourceExA.mpkinfo` (with MD5 trailer).
   - Downloads all `plan.Items` to `LocalData\Patch\.collapse_download` and atomically moves them into place (`NeteaseGamesUpdateApplier.ApplyAsync`: packages → indexes → base loose files → engine files → side files).
   - Writes complete vendor bookkeeping (`WriteFreshInstallBookkeeping`: `pkgversion` derived from `Resources.mpkinfo` / `dump.config`, `pkgcheck`, `latest_engine_ver`, `fenbao_mode`, `dxmode`, `cur_driver`, `patch_info`, `gameversion`, dual `versiondata.json`, and `patchmd5_windows64_normal.txt` as the final commit point).
   - Post-commit gate `ValidateInstalledState` verifies all 12 required state files, binary v4 MD5 integrity, zero uncheckpointed SQLite WALs, and version parity.

## 5. Native Full-Tier Incremental Update Pipeline (`NeteaseGamesPlanMode.Update`)

Every update plan is unified inside a single `NeteaseGamesDownloadPlan`:

1. **Engine diff** (`NeedsEngineFileDownload`): When `HasEngineUpdate` is `true`, compares each remote `md5_engine.txt` entry against both disk size and local `Engine\md5_engine.txt` `(Hash, Size)` — ensuring same-size hash-changed files are never skipped. Always refreshes `Engine\md5_engine.txt`.
2. **Delta tier diff** (`NeedsPackageDownload`): Compares each delta package/index against announced size, and validates each shard against `diskLength >= indexPayloadEnd` using `marker = shardIndex * 2`.
3. **Side-file refresh**: Updates `shadercachelist_dx12.txt` when `@shadercachelistmd5@` changes and `patchlist_windows64_normal.txt` when `ContentVersion` changes.
4. **Incremental Base & Shader patching (`NeteaseGamesIncrementalPatcher`)**:
   - Triggered when `@bigpatchmd5@` or `@shadercachelistmd5@` moves on an existing installation.
   - Reads existing local SQLite rows via `NeteaseGamesBaseIndex.ReadRows` (failing closed if a non-empty `-wal` exists or any cell overflows).
   - Diffs `(Size, Hash)` against remote `patchlist_windows64_normal_mpk.txt` / `shadercachelist_dx12.txt` to compute exact changed/added resources and removed paths.
   - Selects the minimal set of size-consistent chunks from `big_{contentVersion}` / `big_{@base_version@}` (choosing `baseVersion` only when `(Size, Hash, Paths)` all match, with automatic cross-directory fallback on 404).
   - Downloads all needed chunks into staging first; on success, slices only the changed resources and appends them past the end of the active tail shard (`ShardEnds[maxShard]`, rolling over at 500 MiB) without modifying any previously committed byte ranges.
   - Atomically replaces `Patch.mpkinfo` (preserving full `extra_mpkinfo_families`) and/or `ResourceExA.patchinfo` + binary v4 `ResourceExA.mpkinfo`.
   - `VerifyBaseTierCompletable` allows base-tier moves whenever `BaseIncrementalPatch.IsComplete` is `true` and still fails closed for `@is_full@` or unresolved base changes.
5. **Atomic commit**: After `NeteaseGamesUpdateApplier.ApplyAsync` moves all delta/engine/side files into place, refreshes engine bookkeeping (`RefreshEngineUpdateBookkeeping` if `plan.HasEngineUpdate`) and writes `patchmd5_windows64_normal.txt` (preserving the blank 5th line `\n\n{`). If interrupted before the final commit, retrying cleanly skips already-updated shards and resumes remaining downloads.

## 6. Download Hardening, Progress & Integrity

- **Progress tracking**: `NeteaseGamesProgressTracker` folds streaming chunk bytes (`AddBytes`), completed chunk counts (`AddDelta`), and `NeteaseGamesDownloader` phase totals (`SetAbsolute`) into one strictly monotonic counter.
- **Inner progress ring (`ProgressRingPerFile`)**: `NeteaseGamesPerFileProgressTracker` pins a single active transfer (shard-level for fresh assembly, file/chunk-level for updates) in FIFO order and invokes Collapse's callback outside the lock.
- **Transfer integrity**: Strict HTTP 206 `Content-Range` parsing, Collapse `SpeedLimiterService` integration, per-host retry with mirror failover, and `ResolveTargetPath` root-escape validation.
- **Integrity & Repair (`NeteaseGamesGameIntegrity`)**: Exposed via unmanaged PE exports and `TryGetApiExport` (`CheckGameIntegrity` / `RepairGame`), auditing local bookkeeping, SQLite WALs, binary v4 MD5, base shard bounds, shader list MD5, engine files, and delta shards/layouts with atomic JSON reporting.

## 7. Direct Launch, Settings, Localization & COM ABI

- **Launch (`NeteaseGamesGameLauncher`)**: Spawns `Engine\Binaries\Win64Release\ywzh.exe` directly (`UseShellExecute + runas`, working directory = exe directory), applies user settings (`--dx12`/`--dx11`, `--use-pso-precache=1|0`), optionally injects DPAPI-decrypted UniSDK environment variables briefly around spawn, and tracks both `ywzh.exe` and `ywzh_.exe` by full executable path.
- **Settings & Localization**: `NeteaseGamesGameSettingsStore` builds Collapse's native `GameSettingsPage` and persists per-profile JSON; `NeteaseGamesLocalization` provides zero-reflection `zh-CN`, `zh-TW`, `en-US`, `ja-JP`, and `ko-KR` translations following `SharedStatic.PluginLocaleCode`.
- **NativeAOT & COM ABI**: Supports both standard and `MANUALCOM` (`ReleaseNoReflection`) builds. `Directory.Build.targets` strips global `Version*` properties from submodule references so `PluginStandardVersion` stays `0.1.7.0`, while baking `/p:PluginVersion=...` into `PluginVersion.g.cs`. Automated CI gates validate PE32+ zero-CLR headers (`Test-NeteaseGamesPackage.ps1`) and live COM vtable calls (`Test-NeteaseGamesNativePlugin.ps1`).
