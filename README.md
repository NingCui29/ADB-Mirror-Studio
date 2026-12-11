# Mirror Studio

<p align="center">
  <img src="commercial/src/AdbMirrorStudio.App/Assets/Square150x150Logo.scale-200.png" width="128" alt="Mirror Studio 应用图标" />
</p>

面向 Windows 的 Android 设备连接、低延迟屏幕镜像、录屏、文件传输与诊断工具。全部功能免费，无账户、无订阅、无激活、无广告和功能分级。

## 下载

当前发行版 **Mirror Studio 3.4.0**（`V3.4.0-2026.12.11`），适用于 Windows x64。

- [安装版（推荐）][完整安装包]
- [便携版](https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/Mirror-Studio-V3.4.0-2026.12.11-win-x64.zip)
- [3.3.0 → 3.4.0 增量安装包][增量安装包]
- [兼容安装包（供应用内更新使用）](https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/ADB-Mirror-Studio-Setup-V3.4.0-2026.12.11-win-x64.exe)
- [SHA-256 校验清单][校验清单] · [第三方组件源码](https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/Mirror-Studio-V3.4.0-third-party-sources.zip)
- [GitHub 发布页](https://github.com/NingCui29/ADB-Mirror-Studio/releases/tag/V3.4.0-2026.12.11)

已安装 `V3.3.0-2026.12.10` 的用户可在应用内升级，也可按[增量升级步骤](#增量升级步骤)手动升级。两个完整安装包内容相同，带 ADB 前缀的文件供旧版应用内更新使用。

## 3.4.0 更新

- **界面测试**　从主导航进入，可读取控件树、编排和运行测试步骤。
- **性能检测**　新增主屏 FPS 统计。实时和历史趋势图可切换显示指标，旧报告保留原有的前台窗口统计口径。
- **设备路径与终端**　路径浏览支持后退、前进、上一级和常用位置。终端按使用记录排列常用命令。

<details>
<summary>展开完整功能列表</summary>

[查看确认版交互原型](docs/prototypes/mirror-studio-mirroring.html)

- USB、IPv4、IPv6 和主机名 ADB 连接
- 左侧提供可搜索的设备选择器，以及屏幕镜像、性能检测、界面测试、文件管理、应用管理和终端入口。底部提供任务中心与设置
- 屏幕镜像在主窗口显示实时画面，支持键盘、鼠标、截图和全屏。画质预设位于设置
- 任务中心按状态查看镜像会话、传输任务和录屏文件
- 设置集中管理外观、设备刷新、系统健康、更新与本地数据
- 同一分发形态内单实例运行；重复启动会唤醒已有窗口
- Android 11+ mDNS 发现与六位配对码无线配对
- 记忆最近 10 个成功连接的无线地址，仅供手动选择，绝不自动重连
- 流畅、均衡、高清、演示四档 scrcpy 镜像预设
- 内嵌镜像支持 H.264 和 MKV 视频录制。可在画面工具栏开始或停止录屏
- 独立窗口支持自动选择设备编码器、MP4/MKV 录屏和多窗口排列
- 在“界面测试”中可读取 Android 控件树、编排测试步骤，记录断言结果、截图和 Logcat
- 镜像页的混合拖放按设备分批执行，任务中心可查看各 APK 安装与普通文件推送的结果
- APK 覆盖安装
- 多选、拖放、逐项状态和可取消的文件上传队列
- 从设备下载文件或目录
- 设备详情、电池、存储、截图和 Logcat 导出
- 可开关的整机 CPU/GPU/内存/DDR 性能监测：默认关闭，开启后显示实时占用、最近 30 秒平均占用、CPU/GPU 温度及 DDR 频率；关闭后停止采样并隐藏指标
- “性能检测”工作区支持定时或不限时采集 CPU、GPU、DDR、内存和主屏 FPS，按检测查看全程趋势、缺失原因和复测信息，可导出 Markdown 报告或 CSV 采样明细
- 镜像工具栏提供返回、主屏、最近应用、电源、音量和截图快捷控制
- 用户应用读取、启动、强制停止和确认卸载
- 无需读取应用列表，直接按 Android 包名确认卸载
- 指定目标设备的内置 ADB Shell 控制台，支持从历史列表或用 ↑ / ↓ 取回最近运行的命令
- ADB、scrcpy、mDNS 与 PATH 冲突诊断
- WinUI 3 提供毛玻璃、暖灰（`#F6F3ED`）和石墨灰（`#17181A`）三种外观。毛玻璃默认跟随系统明暗，也可固定为亮色或深色。透明度可调至 0–100%（默认 50%），窗后模糊由 Windows 提供
- 支持 Per-Monitor V2 DPI 感知。窗口宽度小于 900 个逻辑像素时，设备和导航移到内容上方
- 成功提示以右下方浮层显示，5 秒后自动收起；错误、警告和处理中提示保留
- 检测 GitHub 新版本，在校验文件名、大小和 SHA256 后下载并启动安装程序

</details>

## 系统要求

- Windows 10 1809（Build 17763）或更高版本
- x64 处理器
- Android 5.0 或更高版本
- USB 调试或无线调试已启用

安装版和便携版均为自包含版本，已包括 .NET、Windows App SDK、ADB 和 scrcpy。

## 安装与运行

### 安装版

1. 下载 `Mirror-Studio-Setup-V3.4.0-2026.12.11-win-x64.exe`。
2. 核对上方 SHA256 后运行安装程序。
3. 从开始菜单打开 Mirror Studio。

默认安装在当前用户目录，无需管理员权限。覆盖安装保留现有设置。静默卸载也会保留设置和性能检测报告。

### 增量升级步骤

3.3.0 安装版可在「设置 → 系统维护」点击「检查更新」。出现增量包提示时，选择「下载更新」即可，也可以选择「下载完整包」。手动升级按以下步骤操作。

1. **确认来源版本。** 在 Mirror Studio 的「设置 → 系统维护」查看「正式发行版」。增量包适用于通过安装包安装的 `V3.3.0-2026.12.10`，版本号需要包含相同的打包日期。
2. **手动下载。** 在 [3.4.0 发布页](https://github.com/NingCui29/ADB-Mirror-Studio/releases/tag/V3.4.0-2026.12.11)的附件中选择 [3.3.0 → 3.4.0 增量安装包][增量安装包]。
3. **核对 SHA-256。** 在下载目录打开 PowerShell，运行下方命令，把输出的 `Hash` 与 [SHA-256 校验清单][校验清单]中同名文件的哈希比较。两者一致后再运行安装器。

   ```powershell
   Get-FileHash -Algorithm SHA256 -LiteralPath '.\ADB-Mirror-Studio-Update-V3.3.0-2026.12.10-to-V3.4.0-2026.12.11-win-x64.exe'
   ```

4. **运行增量包。** 停止正在进行的录屏并退出 Mirror Studio，双击下载的 EXE，按提示完成安装。增量包会自动使用原安装目录并保留应用设置。
5. **确认升级。** 从开始菜单重新打开 Mirror Studio，在「正式发行版」一栏确认显示 `V3.4.0-2026.12.11`。

### 何时使用完整安装包

遇到以下情况，请使用 [3.4.0 完整安装包][完整安装包]。

- 首次安装，或从其他完整版本号升级到 3.4.0。
- 原安装目录被手动移动，或安装文件有缺失、被修改。
- 增量安装器提示「无法应用增量更新」。运行完整安装包并覆盖原安装目录，可保留已有设置。

便携版用户可下载并解压新的便携 ZIP。需要从便携版切换为安装版时，使用完整安装包。

### 便携版

1. 下载 `Mirror-Studio-V3.4.0-2026.12.11-win-x64.zip`。
2. 完整解压 ZIP，不要直接在压缩包中运行。
3. 双击 `AdbMirrorStudio.App.exe`。

当前安装程序尚未配置 Authenticode 代码签名，Windows 可能显示“未知发布者”。请只从本仓库 Release 下载并核对 SHA256。

安装版与便携版共享 `%LOCALAPPDATA%\AdbMirrorStudio` 设置目录。Windows App SDK 的应用身份边界可能允许两者同时运行，请勿并行启动两种分发版本。

## 快速连接

### USB

1. 在手机中开启“开发者选项”和“USB 调试”。
2. 使用支持数据传输的 USB 线连接电脑。
3. 在手机端允许 USB 调试授权。
4. 在左侧设备栏刷新并选择设备，再进入“屏幕镜像”启动镜像。

### Android 11+ 无线配对

1. 打开手机“开发者选项 → 无线调试”。
2. 选择“使用配对码配对设备”。
3. 在设备栏的“连接设备 → 无线配对”中输入配对地址和六位配对码。
4. 配对后使用无线调试主页面显示的连接地址手动连接。

配对端口和连接端口通常不同。不要将 ADB 端口暴露到公网。

## 应用内更新

检查到后续新版本时，可在「设置 → 系统维护」选择「下载更新」。

1. 只接受固定 GitHub 仓库的 HTTPS Windows x64 安装包。
2. 优先比较三段基础版本号，三段相同时比较打包日期。安装包文件名和包内完整版本必须与发行标签一致。
3. 下载到 `.download` 临时文件并显示进度，可随时取消。网络中断后可继续下载。
4. 文件大小和 GitHub SHA256 均一致后才更名并启动。
5. 启动安装器后正常关闭当前应用，继续覆盖升级。

校验信息缺失或不一致时不会启动文件，界面会显示错误信息。

## 隐私与安全

- 不收集或上传设备信息、连接地址、文件路径、镜像内容和日志
- 不包含遥测、广告 SDK、在线激活或商业授权服务
- 设置、无线连接历史、Shell 命令历史和崩溃日志仅保存在 `%LOCALAPPDATA%\AdbMirrorStudio`
- 无线地址只记忆、不自动重连
- Git 通过忽略规则和 CI 审计阻止设置、日志、令牌、私钥及本机路径进入仓库
- 正式发布包不包含 PDB、转储、日志、环境变量文件、密钥材料或本机用户路径

## 构建

需要 .NET 10 SDK、Windows 10/11 SDK；生成安装器还需要 NSIS 3。

运行隐私审计：

```powershell
.\commercial\scripts\test-privacy.ps1
```

运行测试：

```powershell
.\.tools\dotnet\dotnet.exe test `
  .\commercial\tests\AdbMirrorStudio.UnitTests\AdbMirrorStudio.UnitTests.csproj `
  --configuration Release
```

生成便携包：

```powershell
.\commercial\scripts\build-release.ps1
```

生成安装程序：

```powershell
.\commercial\scripts\build-installer.ps1
```

## 工程结构

- `AdbMirrorStudio.Domain`：设备、镜像和设置模型
- `AdbMirrorStudio.Application`：业务接口与协调逻辑
- `AdbMirrorStudio.Infrastructure`：ADB、scrcpy、进程、诊断、持久化和更新实现
- `AdbMirrorStudio.App`：WinUI 3 页面与视图模型
- `AdbMirrorStudio.UnitTests`：解析、命令、安全更新、设置和并发回归测试

外部命令使用独立参数列表执行，不通过 shell 拼接；支持超时、取消和进程树清理。

## 文档

- [V3.4.0-2026.12.11 发行说明](commercial/RELEASE-NOTES-V3.4.0-2026.12.11.md)
- [V3.3.0-2026.12.10 发行说明](commercial/RELEASE-NOTES-V3.3.0-2026.12.10.md)
- [V3.2.0-2026.12.10 发行说明](commercial/RELEASE-NOTES-V3.2.0-2026.12.10.md)
- [V3.1.0-2026.12.09 发行说明](commercial/RELEASE-NOTES-V3.1.0-2026.12.09.md)
- [V3.0.3-2026.12.08 发行说明](commercial/RELEASE-NOTES-V3.0.3-2026.12.08.md)
- [V3.0.2-2026.12.08 发行说明](commercial/RELEASE-NOTES-V3.0.2-2026.12.08.md)
- [V3.0.1-2026.12.08 发行说明](commercial/RELEASE-NOTES-V3.0.1-2026.12.08.md)
- [V3.0.0-2026.12.07 发行说明](commercial/RELEASE-NOTES-V3.0.0-2026.12.07.md)
- [V2.1.0-2026.11.27 发行说明](commercial/RELEASE-NOTES-V2.1.0-2026.11.27.md)
- [V2.0.1-2026.11.25 发行说明](commercial/RELEASE-NOTES-V2.0.1-2026.11.25.md)
- [V2.0.0 发行说明](commercial/RELEASE-NOTES-V2.0.0.md)
- [V2.0.0 发布验收](commercial/DEVICE-QA-V2.0.0.md)
- [完整使用、开发和发布手册](commercial/README.md)
- [V1.9.0 发行说明](commercial/RELEASE-NOTES-V1.9.0.md)
- [V1.9.0 发布验收](commercial/DEVICE-QA-V1.9.0.md)
- [V1.8.1 发行说明](commercial/RELEASE-NOTES-V1.8.1.md)
- [V1.8.1 真机验收](commercial/DEVICE-QA-V1.8.1.md)
- [V1.8.0 发行说明](commercial/RELEASE-NOTES-V1.8.0.md)
- [V1.8.0 真机验收](commercial/DEVICE-QA-V1.8.0.md)
- [V1.7.0 发行说明](commercial/RELEASE-NOTES-V1.7.0.md)
- [V1.7.0 真机验收](commercial/DEVICE-QA-V1.7.0.md)
- [V1.6.0 发行说明](commercial/RELEASE-NOTES-V1.6.0.md)
- [V1.6.0 真机验收](commercial/DEVICE-QA-V1.6.0.md)
- [设备性能监测说明](docs/device-performance-monitoring.md)
- [V1.5.0 发行说明](commercial/RELEASE-NOTES-V1.5.0.md)
- [V1.5.0 真机验收](commercial/DEVICE-QA-V1.5.0.md)
- [V1.5 UI 信息架构](docs/ui-information-architecture-v1.5.md)
- [V1.4.0 发行说明](commercial/RELEASE-NOTES-V1.4.0.md)
- [V1.3.2 发行说明](commercial/RELEASE-NOTES-V1.3.2.md)
- [V1.3.1 发行说明](commercial/RELEASE-NOTES-V1.3.1.md)
- [V1.3.0 发行说明](commercial/RELEASE-NOTES-V1.3.0.md)
- [V1.2.0 发行说明](commercial/RELEASE-NOTES-V1.2.0.md)
- [V1.1.0 发行说明](commercial/RELEASE-NOTES-V1.1.0.md)
- [V1.0.0 发行说明](commercial/RELEASE-NOTES-V1.0.0.md)
- [版本管理规则](commercial/VERSIONING.md)
- [隐私说明](commercial/PRIVACY.md)
- [免费使用许可](commercial/FREE-USE-LICENSE.md)
- [第三方组件归属](commercial/THIRD-PARTY-NOTICES.md)

本项目仅应用于用户拥有或已获明确授权的 Android 设备。不得用于未经授权的访问、监控或数据复制。

[完整安装包]: https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/Mirror-Studio-Setup-V3.4.0-2026.12.11-win-x64.exe
[增量安装包]: https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/ADB-Mirror-Studio-Update-V3.3.0-2026.12.10-to-V3.4.0-2026.12.11-win-x64.exe
[校验清单]: https://github.com/NingCui29/ADB-Mirror-Studio/releases/download/V3.4.0-2026.12.11/SHA256SUMS.txt
