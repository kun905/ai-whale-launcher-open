# AI Whale 启动器

Windows 上的第三方 Codex 启动器。可以安装或更新 Codex，在多个 ChatGPT 官方账号之间选择，也可以使用自己的 AI Whale 账号，按设备选择计费分组。

**v0.1.4-beta.1 测试版**　[安装包](https://github.com/kun905/ai-whale-downloads/releases/download/v0.1.4-beta.1/AI-Whale-Launcher-0.1.4-beta.1-windows-x64-setup.exe) · [便携包](https://github.com/kun905/ai-whale-downloads/releases/download/v0.1.4-beta.1/AI-Whale-Launcher-0.1.4-beta.1-windows-x64-portable.zip) · [发布说明和校验文件](https://github.com/kun905/ai-whale-downloads/releases/tag/v0.1.4-beta.1)

日常使用可选择 [最新正式版](https://github.com/kun905/ai-whale-downloads/releases/latest)。启动器只检查正式版，测试版需要手动下载。请在 PowerShell 中用 `Get-FileHash -Algorithm SHA256 文件路径` 核对发布页的 `SHA256SUMS.txt`。更新清单附有签名。启动器 EXE 尚未进行 Windows Authenticode 签名，系统可能显示未知发布者。

## 开始使用

支持 Windows 10 / 11 x64，需 .NET Framework 4.8 和 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。

1. 测试版有独立的安装目录和快捷方式，与正式版共用本机数据。便携版请完整解压到新目录，再运行 `AIWhaleLauncher.exe`。
2. 已安装 Codex 时如未自动识别，点「选择程序或文件夹」，选择 `ChatGPT.exe`、`Codex.exe` 或安装目录、`app`、`resources` 文件夹。验证通过后会记住位置。已有便携版也能在「安装与更新」中更换。需要全新安装时，可下载 MSIX 版或便携版，也可点「从 MSIX 包安装」选择官方 x64 安装包。
3. 选择一种登录方式。切换前请保存任务并退出已打开的 Codex。再次启动时核对实际账号和工作区。
4. 在「本机工具」管理对话同步、当前账号的语言和插件目录。另见 [使用说明](packaging/使用说明.txt)。

| 登录方式 | 操作 | 账号和计费 |
| --- | --- | --- |
| 官方账号 | 选择「添加账号」，在系统浏览器完成 ChatGPT 授权。可为账号添加备注，之后直接选中并启动。 | Codex 管理官方登录。列表按可用信息展示脱敏邮箱、套餐和工作区。官方请求不走 AI Whale。 |
| AI Whale 账号 | 在启动器的私密站点窗口登录，核对配对码并确认。可转到系统浏览器继续。首次使用须选择本机分组。 | 继续使用 AI Whale 的设备授权和计费。可选 GPT Plus、GPT Pro 和 GPT Pro 200，具体以服务器授权为准。不同电脑可以选不同分组。 |

## 安装与重开

- **MSIX 安装**　检测到同版或更高版本的可用安装时直接复用。若注册失败，先看提示的 [Windows 错误码](https://learn.microsoft.com/en-us/windows/win32/appxpkg/troubleshooting)，保存任务并完全退出 Codex。可选「重新注册 MSIX」，也可点「用 Windows 安装程序打开」，在系统窗口中完成后点「重新检测」。只要缓存的安装包验证通过，就不必重新下载。
- **关闭后再打开**　AI Whale 模式会检查自己的独立目录。遇到 Codex 自动排版或插入其他设置时，启动器会先加密备份，再修复中转服务商和选择项。不会要求提升 Windows 权限或修改原来的 `.codex` 配置。
- **无法合并时**　只有确认「备份并重建」才会重置 AI Whale 独立目录下的 `config.toml`，其中的自定义设置会被重置，对话和官方账号保持不变。完成后再点启动。若重建后文件未再次改变，可在「本机工具 → 撤销重建」恢复上一次配置。

## 本机对话同步（默认开启）

首次使用默认开启。已手动关闭同步的用户升级后仍保持关闭。保存任务，完全退出 Codex，选好官方账号或 AI Whale 账号，点击启动即可。每次启动前会把其他账号中可合并的对话和项目同步到当前账号。首次同步可能需要一些时间。即使对话没有变化，也会检查项目列表和对话归属。

### 只有第一句话，或缺少分支对话

1. 保存任务，完全退出 Codex 和旧启动器。安装测试版，或将便携包完整解压到新文件夹。请保留原来的对话和项目。
2. 选择要使用的账号，进入「本机工具 → 本机对话同步」，打开总开关和「导入原有记录」，点「立即同步」。直接从启动器打开 Codex 也会检查旧副本。即使显示新增 0 条，也可能修复多轮消息。
3. 首次检查用时取决于本地对话大小。完成后核对同步详情里的轮数，再打开原对话查看第一轮、中间和最后一轮的回复。若有分支缺少父对话，在「管理来源 → 选择历史目录」指定原来的完整 `.codex` 或自定义 `CODEX_HOME`，再同步。
4. 若仍有正文未确认，请先更新 Codex 桌面端并退出后重试。需要反馈时，提供启动器及桌面端版本、同步详情的数字即可，勿发送对话内容、数据库、账号文件或密钥。

新版会检查已导入的分页历史。启动器在本机临时目录中用所选 Codex 组件重建消息索引，不在原账号中恢复活动会话，不调用模型。核对记录边界后，以事务向目标账号的 `thread_history_1.sqlite` 补入缺失的轮次和消息，更新已确认的读取进度。已有消息正文不覆盖。临时副本在本轮检查结束后清理。两版共用本机数据，切回旧版不会撤销已修复的消息索引。

支持父记录完整、引用位置可以验证的本机分支，父对话后来新增的回复不会混入分支。统计轮数按本机各段实际保存的消息轮次计，分支继承的前文只计一次。仅云端保存的记录、缺失的原文件、格式不兼容或账号限制仍可能导致内容不可见。

### 已有对话，却看不到项目文件夹

1. 退出 Codex 和旧启动器，安装本测试版或把便携包完整解压到新目录。无需重装 Codex，也不用删除之前同步的对话。
2. 在「本机工具 → 本机对话同步」确认「同步项目文件夹」开启。选好要使用的账号后点「立即同步」，或直接启动 Codex。同步结果会显示项目总数和本次新归类的对话数。
3. 如果发现的项目数为零，进入「管理来源 → 选择历史目录」，选择原来的 `.codex` 或自定义 `CODEX_HOME` 目录。这里需要保存项目列表的目录，单独复制的对话文件可能不包含项目列表。

**项目同步范围**　保留可访问的本地项目、名称、同一项目的多个文件夹和空项目。原有归属优先，只有缺少记录时才按工作目录匹配最具体的项目。可识别的独立对话、远程对话和已归档对话不会被强行放到活动项目。当前账号的自定义名称、已有顺序和手动归属优先。只登记本地路径，项目文件仍在原处。不会创建缺失的目录、自动信任项目或同步云端及远程文件。网络路径、链接和不可访问的目录会跳过。目录信任提示仍由 Codex 决定。

**单独关闭**　只关「同步项目文件夹」可继续同步对话。关闭「导入原有记录」后只同步启动器内的账号。关闭总开关会暂停两者，已有副本和项目保留。

### 来源、隐私和备份

- **范围**　同一 Windows 用户下，启动器默认从 `%USERPROFILE%\.codex` 和 `CODEX_HOME` 单向读取本机对话和项目记录。原始目录不回写。不会导入登录、密钥、信任配置、窗口布局或待发送消息，不会从云端或其他电脑拉取对话。
- **原有对话为零**　点「本机工具 → 本机对话同步 → 管理来源」看检测数量。若原来用了另一个目录，点「选择历史目录」，选择原来的 `.codex`、`sessions` 或 `archived_sessions`，再点「立即同步」。这里需要选择存放历史的目录，和安装 Codex 的目录不同。「导入原有记录」可单独关闭。
- **查看**　点「本机工具 → 本机对话同步」查看结果或点「立即同步」重新检查。已登录时也能点「本机对话」，先同步，再搜索当前目录最近的未归档对话（最多 2,000 条）。选中后用当前账号请求 Codex 打开该对话。能否在侧栏显示和打开由 Codex 版本、账号筛选和工作区权限决定。如果打开受限，请切回原账号查看。启动器不会替你发送消息。
- **隐私与费用**　同步在本机完成，启动器不会把对话上传到同步服务器。继续发消息时，Codex 会把相关上下文发送给当前选择的服务商，AI Whale 模式按当前授权和分组计费。若多个账号的内容需要隔离，请在第一次启动 Codex 前关闭同步。关闭后停止合并，已有副本会保留。
- **保留原记录**　支持普通和 Zstandard 压缩的本地对话、标题与归档状态。同一对话仅在已有记录一致时追加新内容。两边各自新增了不同内容、无法核实父记录的分支、格式不支持或文件占用时会保留原记录并提示。已记录的删除不会被同步到其他账号，也不会自动从其他账号恢复。取消会停止后续同步，已处理完的对话保留。
- **本机存储**　追加前将目标的上一版保留在 `%LOCALAPPDATA%\AIWhale\Launcher\LocalHistory\previous`。同步索引使用 Windows DPAPI 保护。对话副本和备份与 Codex 的本地文件一样可能含敏感信息，请留意磁盘空间和本机访问权限。

- **项目记录**　通过所选 Codex 的本地 app-server 创建项目并关联已同步的对话。单独更新目标账号侧栏的项目、排序、对话归属、所属主机和项目编号映射。已有的 SQLite 格式会校验版本并使用事务，新目录使用 JSON。更新前用 Windows DPAPI 备份上一次的项目字段，保存在 `LocalHistory/before-projects-*.dpapi`。读取带有未合并日志的 SQLite 文件时，会在本机创建临时只读快照供查询，完成后移除。关闭 Codex 再同步。若版本不支持、文件损坏或被占用，启动器会显示提示，已同步的对话仍可保留。

## 本机工具

- **界面汉化**　点击「设为中文」后重新启动 Codex。可恢复原语言。手动更改语言后会保留手动选择。程序通过 Codex 的本地配置接口设置简体中文，翻译覆盖范围取决于桌面端版本。
- **插件市场修复**　点「开始检测」后可初始化、修复或重建官方目录。确认后下载 [OpenAI 插件目录的指定版本](https://github.com/openai/plugins/tree/9eb71b6f05d57134d5f7ec35875f9e6bf0338eb4)，校验 SHA-256、清单和目录，再由 Codex CLI 检查。原目录保留在当前账号目录的 `.tmp/whale-before-*`，验证失败会尝试恢复。独立配置的 Git 市场可逐个刷新。只刷新你信任的来源。修复不会自动安装插件，仍需满足账号和工作区的权限要求。

## 数据与权限

- 安装版、便携版和测试版共用当前 Windows 用户的 `%LOCALAPPDATA%\AIWhale\Launcher`，同一时间只能打开一个启动器。测试版切换账号、修改语言或切换本机分组也会影响这台电脑上的正式版。
- 每个官方账号有独立的 Codex 目录。原先的默认配置、项目和会话留在原处。授权及凭证由官方 Codex 处理。登录识别只读取账号概况，保存在启动器配置中的邮箱已经脱敏。移除备注只移除列表项，如需注销请先在对应 Codex 内退出登录。
- AI Whale 使用独立目录。中转站密码交给本站的登录页面处理。设备凭证和启动器设置由当前 Windows 用户的 DPAPI 保护。便携包不包含账号数据。未经信任的同用户进程仍可能访问本机数据，请妥善保护系统账号。
- AI Whale 模式下的请求会经过本站和上游服务，费用由服务端校验和结算。可在网页[设置设备限额](https://sub.aigcwhale.top/keys)或[撤销授权](https://sub.aigcwhale.top/launcher)。充值使用网站收银台，请核对浏览器登录的账号。卸载会保留账号和 Codex 目录，转交电脑前请先撤销设备并注销账号。
- 本仓库提供启动器和构建脚本。运行官方模式无需 AI Whale 登录。使用 AI Whale 的服务需单独注册并取得授权，仓库没有附带共享额度或上游凭证。

## 从源码构建

在 Windows x64 上安装 PowerShell 7.4 或更高版本、.NET Framework 4.8 和 WebView2。使用系统自带的 64 位 .NET Framework C# 编译器。首次构建会下载指定版本的 WebView2 SDK、Tomlyn、Json.NET、Zstandard 和 NSIS，校验压缩包哈希后再使用。可用 `-Cache` 指定独立目录。

```powershell
git clone https://github.com/kun905/ai-whale-launcher-open.git
Set-Location ai-whale-launcher-open
git switch --detach v0.1.4-beta.1
pwsh -NoProfile -File ./build.ps1
```

运行文件在 `build/app`，安装包和便携包在 `dist`。源码构建默认不签署更新清单。`resources/update-public.xml` 只包含验证用公钥。如果自行发行，请在自己的分支中修改更新地址和源码链接，并使用自己的签名密钥。`tools/Sign.ps1` 可使用本机 Windows 密钥容器进行签名。请勿提交私钥或设备数据。

### 测试

```powershell
# 编译并运行基础测试，跳过 NSIS 打包
pwsh -NoProfile -File ./build.ps1 -TestOnly

# 浏览器布局测试，需安装 Chrome 和 Node.js
npm install --no-save --package-lock=false playwright-core
node ./tests/ui.cjs

# 以下测试需要已安装的官方 Codex，使用临时目录
./build/app/Suite.exe native
./build/app/Suite.exe tools
./build/app/Suite.exe language
./build/app/Suite.exe market-online
./build/app/Suite.exe history
./build/app/Suite.exe history-route
./build/app/Suite.exe history-limits
./build/app/Suite.exe history-pages
./build/app/Suite.exe reopen
./build/app/Suite.exe original
./build/app/Suite.exe projects
./build/app/Suite.exe project-db
./build/app/Suite.exe project-fresh
./build/app/Suite.exe project-existing

# 以下示例需替换成本机路径。recognize 还需要一份已解压的便携版。
./build/app/Suite.exe recognize 'D:\Codex\app\ChatGPT.exe'
./build/app/Suite.exe history-route --desktop 'D:\Codex\app\ChatGPT.exe'
# 仅在已注册同版或更高版本时执行，通过 WhatIf 预演
./build/app/Suite.exe msix-check 'D:\Downloads\Codex-x64.msix'
```

`history` 系列测试会生成虚构的临时对话和独立账号目录，通过本机 Codex app-server 验证切换、续聊、归档、冲突与列表分页。`timeline` 验证首句预览、缺失回复、分页、多级分支与多账号切换。`timeline-window` 生成用于桌面验证的隔离数据。`original` 验证只读导入，`reopen` 验证重开、保留用户设置、配置重建和撤销。`projects` 和 `project-db` 验证旧对话归类、路径匹配、项目映射、重复同步、撤销归属、并发保护和回滚。`project-fresh`、`project-existing` 分别生成首次启动和已有侧栏的临时测试目录，在本机回环地址使用模拟服务商，不启动真实桌面窗口。测试不会调用模型。

`market-online` 会下载公开插件目录，测试校验、回退和重新识别。`tests/provider.py` 接受官方 Codex CLI 路径，在本机回环地址和临时目录中模拟中转请求。`tests/Packages.ps1` 仅适用于有对应签名清单的构建，会临时安装、启动和卸载启动器，建议在干净的测试环境运行。

## 开源与致谢

本版本依照 [GNU AGPL v3.0](LICENSE) 发布。直接复用了 [Codex++](https://github.com/BigPizzaV3/CodexPlusPlus/tree/52538d963f30740ac0fb37fa6a0eccdf5168d210) 的官方账号选择和标识函数，将登录状态控制、邮箱脱敏、语言恢复、插件目录修复及本地对话同步逻辑适配到 Windows 启动器。项目路径处理、项目状态检查与合并参考 [Codex++ 的项目状态模块](https://github.com/BigPizzaV3/CodexPlusPlus/blob/eea63e0369d20677ef600727d78433bc6a170e4f/crates/codex-plus-core/src/codex_app_state.rs)。浏览器授权使用官方 `codex login` 流程。安装管理部分源自 [Codex App Manager](https://github.com/Wangnov/Codex-App-Manager)。

每处复用的源文件、版本、修改内容与依赖许可见 [NOTICE.md](NOTICE.md) 和 [licenses](licenses)。AI Whale 是独立第三方项目，与 OpenAI 或 Microsoft 无隶属关系。Codex 应用和插件由各自的提供方分发。
