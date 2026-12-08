# 代码复查报告：性能检测与 Shell 命令历史批次

- **日期**：2026-12-04（第三轮复查，针对最新工作区）
- **分支**：release-v2.0.1（V2.1.0-2026.11.27 之后的未提交改动）
- **范围**：设备性能检测/报告、Shell 命令历史、设置存储事务化、设备文件下载暂存与取消、更新下载空闲超时、卸载器本机数据分段清理；第三轮补充核对报告图表/导出、FPS 解析、拖放与推送门闩、设置失败回滚及测试替身
- **方法**：通读全部新增/修改文件与 diff，核对调用链与并发语义，运行测试、构建、隐私审计与发布脚本校验

## 验证结果

| 项目 | 结果 |
| --- | --- |
| 单元测试（`AdbMirrorStudio.UnitTests`） | 第三轮重跑：454 个全部通过（22 s；第一轮为 436 个） |
| WinUI App 构建（Debug） | 第三轮重跑：0 警告 0 错误 |
| 隐私审计（`commercial/scripts/test-privacy.ps1`） | 第二轮通过（180 个受追踪文件无违规），第三轮未改动相关规则 |
| 发布脚本校验（`commercial/scripts/test-release-scripts.ps1`） | 第二轮 32 项断言通过（未执行安装包打包），第三轮未改动安装器或脚本 |

## 第一轮问题修复状态

| # | 问题 | 状态 | 证据 |
| --- | --- | --- | --- |
| 1 | 性能报告无保留上限、启动全量加载 | ✅ 已修复 | `JsonPerformanceReportStore` 只按文件名取最近 50 份（`RecentReportLimit`），逐文件容错并统计 `SkippedReportCount`；`MainViewModel.Performance.cs:119-152` 改为打开“检测报告”时按需加载、共享在途任务、失败可重试，内存列表同样截断为 50 份；`PerformancePanel.xaml.cs:238` 触发懒加载，加载中有提示。更早的磁盘文件按文档说明保留，卸载器提供单独删除入口 |
| 2 | 检测异常兜底过窄、静默丢检测 | ✅ 已修复 | `DevicePerformanceDetector.ReadAsync`（:128-141）将 `Win32Exception`/`FileNotFoundException`/`InvalidOperationException` 映射为“无法启动本机 ADB”，双路失败时以 `AdbUnavailableEndReason` 提前结束并保留已采样本；`CapturePerformanceTestAsync` 改为宽 catch 并给出 Error 状态（`MainViewModel.Performance.cs:106-110`） |
| 3 | 反序列化数据未校验、可能打断初始化 | ✅ 已修复 | 新增 `PerformanceSample.HasValidFps()` 与存储层 `IsConsistent`（单调时间、缺项原因、枚举合法性、FPS 一致性）逐条校验，损坏记录跳过并提示；`PerformanceStatistics.Calculate` 对 FPS 用 `HasValidFps` 过滤、其他指标检查 `IsFinite`，改用 `GetValueOrDefault()` |
| 4 | Shell 历史保存与清除竞态 | ✅ 已修复 | `IAppSettingsStore.UpdateAsync` 事务式读-改-写；`JsonAppSettingsStore` 进程内 SemaphoreSlim + 跨进程 `.lock` 文件（5 秒重试、可取消）；VM 用 `_shellHistoryRevision` 做乐观更新与落盘结果调和，两个实例共享文件的合并行为有测试覆盖 |
| 5 | 根目录残留 `generated_20261116_101932.mp4` | ✅ 已处理 | `.gitignore:12-13` 已忽略该本地录屏，`git status` 不再出现未跟踪噪声；文件仍保留在本机，未删除用户数据 |
| 6a | `LiveStatus` Polite LiveRegion 每 2 秒刷新 | ✅ 已修复 | `PerformancePanel.xaml.cs:161-168` 只在状态文本实际变化时更新并触发 LiveRegion；每轮采样只刷新样本和耗时，`PerformanceTestStatus` 在采集期间保持“采集中”，不会再每 2 秒播报 |
| 6b | 新增报告未单独通知 `PerformanceReports` | ✅ 已修复 | `SetPerformanceReports`（`MainViewModel.Performance.cs:147-152`）统一去重、排序、截断并触发属性通知 |

## 第二轮新改动核对

- **设置存储事务化**：`UpdateAsync` 默认接口方法保持测试替身源码兼容；写锁重试只针对共享冲突（HResult 32/33），超时按 IOException 走既有警告路径；损坏文件先备份为 `.corrupt-*.bak` 再写默认值；锁文件由卸载器清理。测试覆盖跨实例读-改-写合并、24 路并发串行化、锁等待取消。
- **设备文件下载**：目录先完整下载到 `.adb-mirror-*.download` 暂存目录再发布，失败/取消清理暂存且不落半成品；目标已存在时仅合并不冲突的新条目；同名文件在下载前拒绝。VM 侧复用 `_fileOperationGate`/`_transferRunning`，新增 `IsDeviceFileDownloadRunning` 与“取消获取”按钮，取消后正确释放门闩与忙碌状态（有测试）。
- **更新下载**：30 秒空闲超时（可注入），按每次读操作重置计时；调用方未取消而网络超时转换为带中文提示的 `TimeoutException`，部分文件清理有测试覆盖。
- **卸载器**：不再递归删除 `%LOCALAPPDATA%\AdbMirrorStudio` 根目录；设置/命令历史/崩溃日志/更新缓存与性能报告分两次独立确认（默认保留），静默卸载全部保留；发布脚本断言同步更新。

## 第三轮复核结果

1. **文档不一致已消除**：`commercial/README.md:84` 已改为“发现本地同名文件时会停止并保留原文件”，与 `ValidateDownloadTarget` 的实现一致。
2. **行为变更已入发布说明**：`commercial/RELEASE-NOTES-NEXT.md` 已列明同名下载保护、卸载数据保留选项和安装包下载 30 秒空闲超时。
3. **仓库卫生已处理**：根目录 MP4 已被 `.gitignore` 精确忽略。
4. **无障碍问题已处理**：实时状态只在文本变化时触发播报；常规两秒采样不再产生重复 LiveRegion 事件。
5. **补充路径未发现新缺陷**：推送、APK 安装、拖放和设备下载的文件门闩/忙碌状态释放对称；Shell 历史清除与记录的修订号调和顺序正确；`FakeSettings` 通过默认接口 `UpdateAsync` 执行读-改-写，真实并发语义由 `JsonAppSettingsStoreTests` 覆盖；报告导出保留 CSV 公式注入防护，图表对缺失值分段绘制。
6. **验证边界**：本轮未连接真实 Android 设备，也未使用屏幕阅读器做手工回归；设备输出兼容性和实际播报体验仍需在 UI 验收时确认。

## 结论

前两轮确认的确定性问题均已处理，第三轮未发现新增功能性缺陷；454 个单元测试与 WinUI Debug 构建再次通过，当前批次可以提交。发布前仍建议按既有流程做真实设备与安装/卸载手工验收。
