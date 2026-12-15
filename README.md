# Codex 用量计

[English](README.en.md) · [下载 Windows x64 版](https://github.com/imww-98/codex-token-meter/releases/latest) · [MIT 许可证](LICENSE)

在 Codex 桌面窗口的标题栏查看**当前对话累计 Token、今日总量、输出速度和剩余额度**。切换对话时，「本对话」跟着当前选择更新。后台任务继续运行也不会把这个数字切走。

<p align="center">
  <img src="docs/titlebar.png" width="510" alt="标题条显示速度、本对话、今日和周剩余">
</p>

<p align="center">
  <img src="docs/details.png" width="45%" alt="深色面板显示当前对话的缓存、输入、输出和周额度">
  <img src="docs/today.png" width="41%" alt="浅色面板显示今日用量和输出速度曲线">
</p>

<p align="center"><sub>界面截图均使用模拟数据。</sub></p>

## 快速开始

1. 在 Windows x64 上打开本机 Codex 桌面应用。推荐 Windows 11 和 .NET Framework 4.8。
2. 从 [Releases](https://github.com/imww-98/codex-token-meter/releases/latest) 下载 `CodexMeter.exe`，放在固定目录，双击运行。无需管理员权限或 API Key。
3. 切回 Codex，标题条会在窗口顶部出现。右键标题条可以开启「登录时启动」，默认关闭。

发布的 EXE 未做代码签名。可用 PowerShell 执行 `Get-FileHash .\CodexMeter.exe -Algorithm SHA256`，与同一版本的 `SHA256SUMS.txt` 对照。也可以从下方源码自行构建。

## 怎么用

| 想做的事 | 操作 |
| --- | --- |
| 看当前对话用了多少 | 悬停「本对话」看精确数值，单击看缓存、未缓存输入和输出明细 |
| 查看一次提问或一整天的消耗 | 在面板切换「本轮」「当前对话」「今日」 |
| 移动或收起 | 左右拖动标题条，右键可居中。点回 Codex 即收起详情 |
| 同时跑多个任务 | 点击面板中的模型名，临时查看其他会话。切换 Codex 对话后恢复自动跟随 |
| 独立悬浮 | 右键取消「跟随 Codex 窗口」，可自由拖动或收成迷你条 |
| 找回隐藏的标题条 | 右键系统托盘中的绿色波形图标，选「恢复标题条」，再切回 Codex |

跟随模式下，切到其他应用、最小化或关闭 Codex 都会隐藏用量计并暂停读取。窗口缩窄时优先保留「本对话」，极窄时只显示波形图标。

## 数字怎么算

- **本对话**包含这条本地对话此前各天的累计用量，可能大于「今日」。优先读取 `thread_token_usage`。只剩索引计数时用 `≈` 标记。新对话、非本地页面或暂时无法识别时显示 `—`。
- **今日**从电脑本地时间零点起，按请求完成时间统计，按响应 ID 去重。只覆盖本机保留的未压缩会话日志。其他设备、已删除或未同步的记录可能不在内。
- **输入与输出**按缓存命中输入、未缓存输入、输出分列。命中率以全部输入为分母，推理包含在输出里。历史上下文可能被重复计入。累计 Token 不能直接换算成订阅余额或费用。
- **tok/s** 按一次输出的 Token 数除以本机日志中对应的生成时长估算，生成结束后刷新。计时包含客户端记录延迟，缺少时间数据时保留最新可用样本。曲线按完成顺序展示最近 20 个有效样本。
- **额度**取本机最近一次收到的账号快照。重置时间过后等待下一条记录。账单和实际可用额度以官方界面为准。

## 本地数据与兼容性

工具通过 Windows 窗口事件定位客户端，用系统自带的 SQLite 组件只读查询本机数据。它不向 Codex 注入代码，不修改 Codex 文件，不读取登录凭据，不主动联网或上传会话内容。

| 数据来源 | 用途 |
| --- | --- |
| `%USERPROFILE%\.codex\sessions` 和 `archived_sessions` 下的 `rollout-*.jsonl` | 解析用量、时间及额度事件，支持 `CODEX_HOME` |
| `.codex-global-state.sqlite` | 匹配桌面端当前选择的本地对话编号 |
| `state_5.sqlite` | 完整记录不可用时读取历史计数参考值 |
| `%LOCALAPPDATA%\CodexMeter\options.ini` | 保存位置、主题和显示偏好 |

这是独立社区工具，与 OpenAI 无隶属关系。桌面端本地格式或窗口布局变化可能影响识别。多个独立窗口共享客户端最近保存的选择，切换时可能有短暂延迟。只有 CLI 或编辑器扩展时，可从托盘关闭窗口跟随，部分指标可能不可用。

## 构建与测试

在 Windows x64 上解压源码或克隆仓库，进入项目目录后运行 PowerShell。构建使用系统 .NET Framework C# 编译器，无需下载 NuGet 包。

```powershell
.\build.ps1
.\validate.ps1
```

生成的程序位于 `bin\CodexMeter.exe`。默认测试使用模拟日志和透明测试窗口。下面的命令按需选择。

| 命令 | 用途 |
| --- | --- |
| `.\validate.ps1 -Demo` | 用模拟数据重新生成 README 截图 |
| `.\validate.ps1 -Live` | 用本机当天的真实用量做集成测试，需要有可识别的本地记录 |
| `.\install.ps1` | 安装到当前用户目录，创建桌面、开始菜单快捷方式和卸载项 |
| `.\install.ps1 -EnableLoginStart` | 安装并启用当前账号的登录自启 |

通过安装脚本部署后，可在 Windows「设置 → 应用 → 已安装的应用」中卸载。便携版先关闭「登录时启动」并从托盘退出，再删除 EXE 即可。

## 反馈与许可

欢迎通过 [Issues](https://github.com/imww-98/codex-token-meter/issues) 反馈。请附 Windows 和 Codex 版本、复现步骤和脱敏后的现象。请勿上传原始会话日志、数据库、登录文件、私有项目路径或包含对话内容的截图。

本项目使用 [MIT License](LICENSE)。
