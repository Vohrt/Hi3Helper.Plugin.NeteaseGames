# NetEase `h74` / Messiah Protocol Reference

Concise specification of the verified NetEase CDN, manifest, archive index, bookkeeping, and launch protocol implemented by `Hi3Helper.NeteaseGames.Core` for *Sea of Remnants* (`h74`).

## 1. Endpoints & URL Signing

| Role | Base URL / Host | Signed? |
|---|---|---|
| Manifests (`OB_*`) | `https://h74.update.netease.com/pl/` | No |
| Notices & images | `https://h74.update.netease.com/game_notice/image/` | No |
| Patch & `big_` chunk CDN | `h74.gph.netease.com` (mirrors: `h74-21.gph.netease.com`, `h74-19.gph.netease.com`) | Optional (accepted signed or unsigned) |
| Engine payload (`mini_pack`) | `h74.gdl.netease.com` | **Required** (403 without signature) |

### URL Signature (`NeteaseGamesUrlSigner`)
Appends `?key1=<md5>&key2=<hex8>` to the request URL:
- `key2 = ((uint)(unixSeconds + 43200)).ToString("x8")` (lowercase 8-digit hex)
- `key1 = md5_lower("p99AkludZnNOkBNQd3ldWkLjGVfC" + requestPath + key2)`, where `requestPath` starts with `/` and excludes host and query string.

## 2. `HEX_` Envelope (`NeteaseGamesCrypto`)

Used for `patchmd5_windows64_normal.txt`, `patch_info`, and optionally on-disk `patchlist_windows64_normal.txt` / `*.mpkinfo`:

```text
"HEX_" + Base64( CyclicXor( zlib(plaintext), key = "netease_joker_h74_encrypt_key" ) )
```

## 3. Remote Manifests

### 3.1 Mini-Pack Manifest (`OB_release_mini_pack_version.json`)
JSON announcing the latest engine payload:
- `current_version`: mini-pack timestamp (e.g. `"202612041623"`), written to `LocalData\Patch\latest_engine_ver`.
- `engine_version`: build identity matching `Engine\Config\Built.version` (e.g. `"261204152013_254cc9fd3_s2-release"`).
- `loose_file_parent_dir`: relative engine payload root on `h74.gdl.netease.com` (e.g. `"loose_file/mini_pack_202612041623"`).

### 3.2 Engine File List (`<loose_file_parent_dir>/md5_engine.txt`)
Plain text, one entry per line: `<relativePath> <uint64Hash> <int64Size>`.
- Entries end with `.1` generation suffix (stripped on disk).
- Normal paths map to `Engine/<pathWithoutSuffix>`.
- `used_del_dir\mpk_res\<name>.1` entries are **real root resource files** mapped to `<gameRoot>/<name>` (`Resources*.mpk`, `Resources.mpkinfo`, `ResourceExA/B.mpk`, `ResourceExA/B.mpkinfo`, `mpk_filelist.info`, `package_resource.info`), **not** deletion markers.
- `md5_engine.txt` itself is saved to `Engine\md5_engine.txt`.
- The 64-bit hash of `used_del_dir\mpk_res\package_resource.info.1` is the exact value of `LocalData\Patch\pkgcheck`.

### 3.3 Patch Manifest (`OB_patchmd5_windows64_normal.txt`)
Header lines followed by a **mandatory blank line** and a JSON object:

```text
<line 0: 17-digit ContentVersion, e.g. 20261207201956842>
<line 1: patchlist uint64 hash>
0
<line 3: PatchVersion, e.g. 6936907>

{"normal": {...}, "@metadata@": {...}}
```

> **Critical**: Line 4 (between `PatchVersion` and `{`) **must** be an empty line (`\n\n{`). Stripping it breaks `ywzh.exe`'s in-game `@metadata@` parser and triggers a false *"client version too old"* modal at the main menu.

Key `@metadata@` fields:
- `@base_version@`: cumulative base chunk directory stamp (e.g. `20261201054339348`).
- `@bigpatchopen@`: branch capability flag (typically `true`).
- `@bigpatchmd5@`: base-tier fingerprint (advances whenever any `big_common` resource changes).
- `@is_full@`: marks a full-package round.
- `@private_res_version@`, `@private_patch_version@`, `@private_script_version@`: per-channel versions (note `@private_script_version@` can legitimately differ from `@private_res_version@` and must be preserved verbatim).
- `@shadercachelistmd5@["shadercachelist_dx12.txt"]`: hash of the active DX12 shader cache list.

### 3.4 Patch List & Shader Cache List
- **`<ContentVersion>/patchlist_windows64_normal_mpk.txt`**:
  - `common` / `windows64_common`: `{ "<virtualPath>": [uint64Hash, int64Size] }` — authoritative hash and size of every base resource.
  - `mpk_script` / `mpk_medium` / `mpk_indep`: `{ "<fileName>": [...hashes, int64TotalSize] }` — downloadable delta shards and v1 indexes (`<ContentVersion>/<section>/<fileName>`).
  - `mpkexclude`: paths stored as standalone files under `LocalData\Patch\` rather than inside `Patch*.mpk` (`prerequisite`, `Misc/lazycode_zstd_dict`, `4a/4a3101465e82fbbdc7e08f834fc82419`).
- **`<ContentVersion>/shadercachelist_dx12.txt`**:
  - `file_list`: `{ "<shaderPath>": [uint64Hash, int64Size] }` — authoritative hash and size of every shader resource.

### 3.5 Chunk Pools (`big_<ver>/bigpatchlist_windows64_normal.txt`, `big_<ver>/bigshadercachelist_dx12.txt`)
- Base pool sections: `big_common`, `big_windows64_common`.
- Shader pool property name is `big_file_list`, but CDN download path section is **`big_shader`**.
- Each chunk entry is `[int64Size, [orderedPaths...], uint64Hash]`.
- **Contiguous concatenation**: A size-consistent chunk's bytes are the exact gapless concatenation of its listed resources in order; resource offsets inside a chunk are simply the running sum of `resourceSizes[path]`.
- **Directory split (`big_{contentVersion}` vs `big_{@base_version@}`)**:
  - `big_{contentVersion}` manifest is authoritative.
  - A chunk whose `(Size, Hash, Paths)` all match `big_{@base_version@}` is downloaded from `big_{@base_version@}`.
  - Any added or modified chunk (including same-size hash changes) is downloaded from `big_{contentVersion}`.

## 4. Archive Index Formats

### 4.1 Delta Package Index — Binary v1 (`script.mpkinfo`, `s_file.mpkinfo`, `indep.mpkinfo`)
Stored inside `HEX_` envelope (little-endian):

```text
u32 version = 1
u32 count
repeat count:
    u16  nameLength
    utf8 name[nameLength]
    u32  offset
    u32  size
    u32  marker        // shardId = ParseShardIndex(fileName) * 2 (e.g. Patch2500.mpk -> 5000)
```

For each shard, `max(offset + size)` is the payload lower bound (`diskLength >= payloadEnd`, as vendor shards may include tail padding).

### 4.2 Base & Shader SQLite Indexes (`Patch.mpkinfo`, `ResourceExA.patchinfo`)
Standard SQLite 3 (page size 4,096) with two tables:
- `meta (key TINYTEXT PRIMARY KEY, value TEXT)`
  - `Patch.mpkinfo`: `max_index` (highest `PatchN.mpk` id), `extra_mpkinfo_families` (sorted JSON array of all delta shard/index file names).
  - `ResourceExA.patchinfo`: `max_index` only (do **not** write a `status` key).
- `info0 (filepath TEXT PRIMARY KEY, value BLOB)`
  - Both string columns in `meta` and `filepath` in `info0` are stored as `BLOB` obfuscated per column with:
    `stored[i] = plain[i] ^ (i < (len % 17) ? 0x2B : 0x35)`.
  - `value` is a 28-byte little-endian struct (`<QHQBBQ` layout):
    - `[0:4]` `u32` resource size (`0` for directory rows)
    - `[8:10]` `u16` shard index (`0` = `Patch.mpk` / `ResourceExA.mpk`, `N` = `PatchN.mpk` / `ResourceExAN.mpk`)
    - `[10:18]` `u64` content hash
    - `[18]` `u8` `INFO_ISDIR` (`1` for direct-parent directory placeholder rows, `0` for files)
    - `[20:24]` `u32` byte offset inside shard

### 4.3 Compiled Binary Index — Binary v4 (`LocalData\Patch\ResourceExA.mpkinfo`, `<root>\Resources.mpkinfo`)
Little-endian binary file with trailing 16-byte MD5 over header + entries:

```text
u32 version = 4
u32 count
repeat count (20 bytes each):
    byte[8] key       // [len8, stem_tail3, murmur3_x86_32(utf8(path), seed=0)] or UUID key
    u32     offset    // 0 for directories
    u32     size      // 0 for directories
    u32     flag      // 1 for directories; (shardId << 1) for files
byte[16] md5          // MD5(bytes[0 .. 8 + count * 20])
```

## 5. Vendor Bookkeeping Files

| File | Source / Format |
|---|---|
| `LocalData\Patch\patchmd5_windows64_normal.txt` | `HEX_`-encoded copy of `OB_patchmd5_windows64_normal.txt` (with blank line 4) |
| `LocalData\Patch\patchlist_windows64_normal.txt` | Current round `patchlist_windows64_normal_mpk.txt` |
| `LocalData\Patch\shadercachelist_dx12.txt` | Current round `shadercachelist_dx12.txt` |
| `LocalData\Patch\pkgversion` | Decimal base package version extracted from root `Resources.mpkinfo` (`"pkgversion"`) or `Engine\Binaries\Win64Release\dump.config` (`Conditions.package_version`) |
| `LocalData\Patch\pkgcheck` | Decimal uint64 hash of `package_resource.info.1` from `md5_engine.txt` |
| `LocalData\Patch\latest_engine_ver` | `mini_pack.current_version` |
| `LocalData\Patch\gameversion` | `CN_windows_<engineShortHash>_<pkgversion>_<patchversion>` |
| `LocalData\Patch\versiondata.json` & `Documents\versiondata.json` | JSON carrying numeric `package_version` and string `patch_version` |
| `LocalData\Patch\fenbao_mode` | `"0"` |
| `LocalData\Patch\dxmode` & `cur_driver` | `"dx12"` |
| `LocalData\Patch\patch_info` | `HEX_`-encoded `{"base": [0, 0], "common": [0, 0]}` |

## 6. Direct Launch & Session Handoff

- **Executable**: `Engine\Binaries\Win64Release\ywzh.exe` (working directory = `Engine\Binaries\Win64Release`, elevated via `UseShellExecute + runas`).
- **Default arguments**: `--start=Python --use-pso-precache=1 "--python-args=innerdesktop;script_mode#RELEASE_MODE" --dx12` (arguments containing `;` are quoted).
- **Process tracking**: The client may spawn `ywzh_.exe`; both `ywzh.exe` and `ywzh_.exe` inside the installation directory are tracked.
- **Optional UniSDK handoff**: Injects `UNISDK_LOGIN_JSON`, `UNISDK_JF_ACCESS_TOKEN`, `UNISDK_JF_REFRESH_TOKEN`, `UNISDK_JF_GAS_JWTTOKEN`, and `UNISDK_SAUTH_STATUS` from DPAPI-protected `session.dat` only for the duration of process startup, then clears them in `finally`.
