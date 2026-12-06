# 完全空目录官方首装取证（2026-11-28）

> 证据目录：`D:\sor-fresh-evidence`。本报告记录的是一次真正空注册表、空游戏目录、
> 空启动器目录后的官方安装，不是从旧安装 patch 更新。

## 环境

- 安装程序：`C:\Users\Voheart\Downloads\setup_ywzh_launcher_OB_1.0.0.0_20260812_171631.exe`
  - 357,602,624 B，网易有效签名，ProductVersion 1.0.0.0。
- 安装前：
  - `C:\Program Files\ywzh_launcher` 不存在；
  - `D:\ywzh` 不存在；
  - HKCU/HKLM `Software\OB_ywzh_launcher_PC` 不存在；
  - 无相关进程；C:/D: 分别约 289/514 GB 可用。
- 目标目录：`C:\Program Files\ywzh_launcher\ywzh_extreme`。
- 当前轮次：`20261127122343448` / patch `6867089` / base `20261125053420498`。

## 运行时结论

1. 安装程序自更新到当前启动器后，写入干净的 `InstPath`，`AdditionalPaths` 随后指向新游戏目录。
2. 首次分卷装配启动时 `fenbao_mode=1`，`Patch.mpkinfo`、`ResourceExA.patchinfo` 先从 4096 B 占位开始，随下载按 rowid 增量写入。
3. 捕获到 `big_common/big_shader` 下载 URL、11,375 个唯一 chunk URL、非空 `PendingBatch` / `FenbaoTmp` / `fenbao` 进程状态。
4. telemetry 明确显示：
   - `state=sort_map_disabled`；
   - `sort_map_available=false`；
   - `sort_map_entries=0`；
   - `use_sorted=0` / `use_seqio=0`；
   - `reorder_list=None` / `reordered_mpk_indices=None`。
   
   因此**首装布局不是由 `sort_map` 生成**，而是由 fenbao/PendingBatch 下载批次直接决定。
5. 增量索引 rowid 按 chunk 成组写入，有效资源可 100% 映射回当前轮次 `bigpatchlist`；
   `size=0` 的行均为目录占位。单个 chunk 可被拆成最多两个连续段，多个分卷并行推进。

## 最终提交点

`COMPLETE` 条件：8 个厂商记账文件全部出现且 `tmp_file` 清空。最终记录：

```text
pkgversion        = 6743677
gameversion       = CN_windows_6f2aa3354_6743677_6867089
pkgcheck          = 2462448220628315564
latest_engine_ver = 202611121627
fenbao_mode       = 0
versiondata.json  = {"package_version": 6743677, "patch_version": "6867089"}
Built.version     = 261109093006_e67af174a_release
```

最终索引：

| 索引 | 行数 | 有效资源 | 分卷 | SQLite |
|---|---:|---:|---:|---|
| `Patch.mpkinfo` | 234,366 | 231,898 | 126 (`max_index=126`) | `integrity_check=ok` |
| `ResourceExA.patchinfo` | 174,723 | 174,721 | 16 (`max_index=16`) | `integrity_check=ok` |

基础层按 rowid 恢复出 10,444 个唯一 chunk、14,032 个 chunk run；有效资源映射当前
`bigpatchlist` 的未命中数为 0。序列开头为 `r_250 → r_7069 → r_4373 → Sounds_59 → …`，
既不是 `bigpatchlist` JSON 顺序，也不是 chunk 数字/字典/大小/hash 顺序。

## 与“更新既有官方安装”的对比

上一轮 `is_first=False` 的官方更新目标索引与本轮真正空目录首装比较：

| 项目 | 完全空目录首装 | 既有安装更新 |
|---|---:|---:|
| 基础有效资源 | 231,898 | 231,898 |
| 基础分卷数 | **126** | **129** |
| 着色器有效资源 | 174,721 | 174,721 |
| 着色器 shard 数 | **16** | **17** |
| 相同资源 hash | 234,366 / 234,366 | — |
| 相同资源 size | 234,366 / 234,366 | — |
| 相同 `(shard, offset)` | **2,468 / 234,366** | — |

两次官方安装的路径集合、hash 和 size 完全一致，但物理布局不同。因此目标布局与
安装历史、下载批次调度或运行时状态相关，**不是仅由当前公开清单决定的纯函数**。

## 对插件的影响

1. `sort_map` 不是布局表，不能据此解除 `Install` 闸门。
2. 单纯改变 `ShardCapacity`、chunk 顺序或“自洽索引”仍不能保证游戏接受。
3. 现在有三种可能路线：
   - 捕获并逆向 `fenbao` 批次的确定性生成规则；
   - 每轮随插件发布一份权威布局映射（需解决版权、体积、轮次同步）；
   - 明确把“纯插件全新安装”列为不支持，仅提供官方启动器接管/修复流程。
4. 当前源码中的 `IsVendorLayoutVerified` 闸门继续关闭，不得重新开放 `Install`。
