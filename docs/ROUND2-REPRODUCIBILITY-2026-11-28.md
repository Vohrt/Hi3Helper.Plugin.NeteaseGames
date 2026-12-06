# 第二轮完全空目录重复实验（2026-11-28）

> 目标：证明或证伪 fenbao 调度器在同一轮次、同一环境、同一完全空目录下是否可复现。
> 证据：`D:\sor-round2`；第一轮对照：`D:\sor-round2\before` 与 `D:\sor-fresh-evidence\after`。

## 实验条件

- 复用同一个网易签名安装程序；
- 删除 `C:\Program Files\ywzh_launcher`；
- HKCU/HKLM `Software\OB_ywzh_launcher_PC` 均清空；
- `D:\ywzh` 不存在；
- 无 PCLauncher / ywzh / Collapse 进程；
- 当前线上轮次仍为 `20261127122343448` / patch `6867089`；
- 全程由 `D:\sor-round2\capture_round2.ps1` 无人值守捕获，不在聊天端推送进度。

`COMPLETE.json` 结果：

```text
Status = COMPLETE
StateFiles = 8/8
TempFiles = 0
Bytes = 71,277,579,865
IncrementalSnapshots = 1170
RuntimeCaptures = 3
```

## 两轮最终产物对比

两轮最终厂商记账完全一致：

```text
pkgversion  = 6743677
gameversion = CN_windows_6f2aa3354_6743677_6867089
pkgcheck    = 2462448220628315564
```

但最终资源布局不同：

| 索引 | 指标 | 第一轮 | 第二轮 |
|---|---|---:|---:|
| `Patch.mpkinfo` | 行数 | 234,366 | 234,366 |
| `Patch.mpkinfo` | 有效资源 | 231,898 | 231,898 |
| `Patch.mpkinfo` | 分卷数 | **126** | **125** |
| `Patch.mpkinfo` | `max_index` | **126** | **125** |
| `Patch.mpkinfo` | 相同 hash / size | 234,366 / 234,366 | — |
| `Patch.mpkinfo` | 相同 `(shard, offset)` | **2,529 / 234,366** | — |
| `ResourceExA.patchinfo` | 行数 | 174,723 | 174,723 |
| `ResourceExA.patchinfo` | 有效资源 | 174,721 | 174,721 |
| `ResourceExA.patchinfo` | 分卷数 | 16 | 16 |
| `ResourceExA.patchinfo` | 相同 `(shard, offset)` | **155 / 174,723** | — |

两个索引在两轮中均为 `integrity_check=ok`，路径集合、hash、size 完全一致，
仅物理布局不同。

## 结论

1. **fenbao 调度器在本实验条件下不可复现。**
   同样完全空目录、同一轮次、同一安装程序，两次安装得到不同布局。
2. 目标布局至少依赖运行时下载完成顺序、并发批次状态或安装器内部随机/时间因素；
   不是当前公开 CDN 清单的确定性函数。
3. 因此“捕获输入并证明可复现”这条路线在当前证据下已被证伪。
4. `IsVendorLayoutVerified` 安装闸门继续保持关闭。
5. 纯插件全新安装若要继续，只能：
   - 每轮随插件发布权威布局映射与厂商记账；或
   - 明确改为官方启动器接管首次安装/修复流程；或
   - 未来取得官方内部调度器算法/随机源并重新证明可复现。
