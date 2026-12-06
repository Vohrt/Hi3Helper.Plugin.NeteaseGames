# 全新安装根因定位与线上 S2（`6929327`）零下载实机验收（2026-12-06）

> 结论：**纯插件全新安装已彻底打通并在线上 S2（`6929327`）完成真机验收**。
> 游戏客户端接受插件自装配的分卷布局（144 个基础分卷 + 12 个着色器分卷），直启 `ywzh.exe`
> 后直接进入游戏登录与公告界面（进程内存 3,913 MB），**`tmp_file` 峰值 0 字节、0 损坏标记、
> 0 次索引改写、0 字节着色器重下**。

## 一、推翻“必须复刻 fenbao 物理分卷顺序”的四个真实根因

2026-11-28 的两轮完全空目录实验已证明官方安装器自己也会产出不同物理布局（126 vs 125 分卷）。
2026-12-06 交叉核对三套官方完成态（`D:\sor-fresh-evidence\after`、`D:\sor-round2\after`、
`D:\sor-reorder-evidence\after`）与 `MChecker.py` / `SimplePatchMpk` 内存取证，定位出此前插件首装触发
约 4 GB `big_shader_*` 重下的四个直接代码缺陷（均与分卷顺序无关）：

1. **缺失二进制 v4 着色器索引 `LocalData\Patch\ResourceExA.mpkinfo`**
   - 官方安装同时产出 `ResourceExA.patchinfo`（SQLite）和 `ResourceExA.mpkinfo`（二进制 v4 索引，引擎运行时直接挂载）。
   - 格式经跨三套官方安装 **524,169 / 524,169 条着色器记录**及根 `Resources.mpkinfo` **682 / 682 条记录**逐字节验证（含尾部 MD5）：
     - `u32 version = 4` + `u32 count`
     - `count × 20 B`：`[8B key, u32 offset, u32 size, u32 flag]`
       - `key[0..4]`：UUID 路径（`XX/XXXXXXXX-XXXX-...`）取 UUID 前 4 位 ASCII 倒序；普通路径取 `[utf8Len & 0xFF] + stem[-3:]`（不足 3 字节左侧补 `0x00`）；
       - `key[4..8]`：`MurmurHash3_x86_32(utf8(path), seed = 0)`（小端）；
       - `flag`：目录为 `1`，文件为 `shardId << 1`；
     - `byte[16]`：`MD5(header + entries)`。
   - 实现见 `Hi3Helper.NeteaseGames.Core/NeteaseGamesBinaryMpkInfo.cs`。

2. **`ResourceExA.patchinfo` 错误写入了 `meta["status"] = {"suffix": 1, ...}`**
   - 三套官方完成态的 `ResourceExA.patchinfo` 中 `meta` **仅含 `max_index` 一行，不含 `status`**。
   - `MChecker.SimplePatchMpk` 读取 `status_suffix` 决定查询 `info{suffix}`；旧代码将数据写入 `info0`
     却硬编码 `suffix = 1`，导致更新器查找不存在的 `info1` 并触发重下整个着色器池。

3. **SQLite 索引目录占位行缺失 `INFO_ISDIR`（`value[18] = 1`）**
   - 官方 `Patch.mpkinfo`（2,468 条目录行）与 `ResourceExA.patchinfo`（2 条目录行）的 28 字节 `value` 结构为
     `<QHQBBQ`（`size, shardId, hash, isDir, isDirty, offset`），所有目录行的 `value[18]` 均为 `1`。
   - 旧 `NeteaseGamesBaseIndexWriter.BuildValue` 将 `value[18]` 全部写 `0`。现已修正。

4. **厂商记账文件全部可从引擎载荷确定性提取**（同时核实 11-28 `6867089` 与 S2 `6929327`）：
   - `pkgversion`：从根 `Resources.mpkinfo` + `Resources*.mpk` 直接读取 `"pkgversion"`（与官方 `get_pkgversion_in_package` 一致），回退 `Engine\Binaries\Win64Release\dump.config` 的 `Conditions.package_version`（11-28 `6743677` / S2 `6894654`）；
   - `pkgcheck`：直接取 `Engine\md5_engine.txt` 中 `used_del_dir\mpk_res\package_resource.info.1` 的 64 位哈希（11-28 `2462448220628315564` / S2 `2109467858989182231`）；
   - `latest_engine_ver`：取 `mini_pack.json` 的 `current_version`（11-28 `202611121627` / S2 `202612011105`）；
   - 同步原子写入 `fenbao_mode=0`、`dxmode=dx12`、`cur_driver=dx12`、`patch_info`（`HEX_` 加密的 `{"base": [0, 0], "common": [0, 0]}`）、`gameversion`、双份 `versiondata.json` 与 `patchmd5`。
   - 另确认松散基础文件由 `patchlist` 的 `mpkexclude ∩ (common ∪ windows64_common)` 动态给出，不再硬编码。

## 二、真机 S2（`6929327`）端到端验收记录

- 测试目录：`D:\sor-acceptance\lab-s2\ywzh_extreme`（独立于 `C:\Program Files\ywzh_launcher`）。
- 线上版本（2026-12-06 17:36 核实）：`20261205183237053` / patch `6929327` / base `20261201054339348` / engine `261120211740_e1149906e_s2-release`。
- 构建产物（全部由生产 C# 规划器、索引写入器与记账写入器生成）：
  - 基础分卷：**144 个**（`75.86 GB`，`Patch.mpkinfo` 261,904 行，`PRAGMA integrity_check = ok`）；
  - 着色器分卷：**12 个**（`5.87 GB`，`ResourceExA.patchinfo` 166,056 行，`PRAGMA integrity_check = ok`；二进制 `ResourceExA.mpkinfo` `3,321,144 B` MD5 通过）；
  - 引擎 + 增量 + 松散 + 辅助文件：343 项；`ValidateInstalledState` 与 `FindTruncatedBaseShards` 均通过。
- 直启 `ywzh.exe` 观察 75 秒实测结果（`D:\sor-acceptance\results-s2-live\s2_live_clean.json`）：

| 验收项 | 实测结果 |
|---|---|
| 窗口与运行状态 | `MainWindowTitle = "遗忘之海"`, `Responding = true`, `WorkingSetMB = 3913 MB` |
| 损坏标记（`*.tag`） | **0 个**（无 `MpkinfoCorrupt.tag` / `ShaderCacheCorrupt.tag` / `FastInitializeFail.tag`） |
| `PreDownload.*` | **0 个** |
| `tmp_file` 峰值文件数 / 字节数 | **0 个 / 0 B** |
| SQLite WAL 写入 | **0 个** |
| `Patch.mpkinfo` 大小与表 | `35,303,424 B → 35,303,424 B`（`[('meta', 2), ('info0', 261904)]`，零改动） |
| `ResourceExA.patchinfo` 大小与表 | `23,908,352 B → 23,908,352 B`（`[('meta', 1), ('info0', 166056)]`，零改动，无 `info1`） |
| `ResourceExA.mpkinfo` MD5 | `270CF2DFEDEFAFB6ADC1E987BA7073C1`（启动前后完全一致） |
| `pkgversion` / `pkgcheck` 启动后核对 | `6894654` / `2109467858989182231`（与客户端写回值完全一致） |
| 公告加载 | 成功拉取 80+ 项 `Documents\notice\*`（表明已越过所有校验进入登录界面） |

据此，`NeteaseGamesGameInstaller.CanCommitFreshInstall` 在所有必需清单、基础/着色器分卷计划与引擎记账输入均就绪时将 `IsVendorLayoutVerified` 置为 `true`，正式开放纯插件全新安装。
