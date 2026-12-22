# AI Whale 启动器

**Windows x64 · v0.2.0 正式版**　[随包使用说明](packaging/使用说明.txt) · [正式版下载](https://github.com/kun905/ai-whale-downloads/releases/latest) · [开源许可与来源](NOTICE.md)

在 Windows 上安装和更新 Codex，选择 ChatGPT 官方账号或 AI Whale 账号。本版采用 Codex++ 管理器的界面组件和 Rust 历史同步代码，沿用 Codex 原来的数据目录、对话索引和项目列表。AI Whale 继续负责设备授权和计费接入。界面只提供上述两种通道。

> **切换会影响原版 Codex。** 切到 AI Whale 后，只要使用同一个数据目录，从原快捷方式启动的 Codex 也会通过 AI Whale 发送请求并计费。关闭启动器后仍然生效。回到旧版或卸载前，请先退出 Codex，在「对话与项目」点「还原设置」，确认当前通道显示「官方」。

旧版启动器会在检查更新时提示下载正式版，确认后再安装。若需要不同账号之间的对话隔离，请避免在同一数据目录使用本版。旧版的同步开关不会隔离共享目录中的数据。

## 从安装到第一次启动

1. 使用 Windows 10 或 11 x64，安装 .NET Framework 4.8 和 [Microsoft Edge WebView2 运行时](https://developer.microsoft.com/microsoft-edge/webview2/)。保存任务并退出 Codex、旧启动器和其他账号切换工具。建议先完整备份重要的 Codex 数据。
2. **安装版**可选独立空目录，升级沿用已登记的正式版安装位置。使用过测试版的用户请从正式版快捷方式启动。**便携版**请完整解压到新目录，运行 `AIWhaleLauncher.exe`。便携包不包含登录状态。两种包使用相同的本机设置。
3. 电脑已装 Codex 且未能自动识别时，点「选择程序或文件夹」，选择 `ChatGPT.exe`、`Codex.exe`、安装目录、`app` 或 `resources` 文件夹。**程序目录决定运行哪个版本，数据目录决定显示哪些记录。** 只有安装新版本才需要 MSIX 文件。
4. 没有可用的 Codex 时，先选 MSIX 或便携版，再点「安装 Codex」。也可选「从 MSIX 包安装」或 Microsoft Store。检测通过后进入「启动与账号」。以后可在「安装与更新」更换版本。
5. 选择账号，点「启动 Codex」。只想切换而暂时不启动时，可点「对话与项目 → 立即切换」。首次处理大目录可能较慢，请等操作结束。取消会停止后续操作，已经生效的变更可能保留。遇到报错请先检查「对话与项目」显示的当前通道。

如果 MSIX 注册失败，请保留提示的 [Windows 错误码](https://learn.microsoft.com/en-us/windows/win32/appxpkg/troubleshooting)。完全退出 Codex，尝试「重新注册 MSIX」或「用 Windows 安装程序打开」，完成后点「重新检测」。验证通过的缓存安装包可继续使用。

## 账号与计费

| 使用方式 | 登录与选择 | 影响范围 |
| --- | --- | --- |
| 官方账号 | 「本机 Codex」跟随当前官方登录。未登录时可点「登录并启动 Codex」，在系统浏览器完成 ChatGPT 授权。Codex 支持多账号时，点「添加账号」后可选择已保存的登录。 | 授权由 Codex 管理。请核对实际登录和工作区。官方通道的模型请求由官方处理。 |
| AI Whale 账号 | 在启动器的站点私密窗口登录，核对配对码并确认。也可移至系统浏览器继续。首次使用须选择本机分组。 | 由服务端校验授权、限额和余额或订阅。支持 GPT Plus、GPT Pro、GPT Pro 200，实际可选项取决于账号权限。 |

- 点选已有账号只改变启动器中的选择。启动 Codex、立即切换、打开所选对话或确认导入旧记录时，会应用所选通道。新增官方登录时，Codex 也可能将它设为当前登录。旧版独立目录中的官方账号可能需要重新授权。
- 多账号功能取决于本机 Codex 提供的账号切换接口。如果版本只支持当前登录，请先使用「本机 Codex」或更新桌面端。移除列表项只在本启动器中隐藏对应账号。要注销官方登录，请在 Codex 中操作。
- **确认换组后，从下一次 AI Whale 请求开始生效。** 不必再次切换通道。每台设备可以选择不同分组，同一站内账号共用余额。已开始的请求仍会结算。充值使用网站收银台，请核对浏览器登录的账号。可在网页[设置设备限额](https://sub.aigcwhale.top/keys)或[撤销授权](https://sub.aigcwhale.top/launcher)。
- 切换和迁移在本机处理。续聊时，Codex 会把相关上下文发送给当前服务商。AI Whale 模式下的模型请求会经过本站及上游。请在发送前确认账号、工作区、通道和分组。运行官方模式无需 AI Whale 登录。使用 AI Whale 的服务需单独注册并取得授权，仓库不含共享额度或上游凭证。

## 怎样检查对话和项目

Codex 原来使用的目录通常为 `%USERPROFILE%\.codex`。若启动器进程设置了 `CODEX_HOME`，使用该目录。原版 Codex 与启动器使用同一个目录时，切换无需先把聊天内容复制到另一个账号。项目文件和本地路径保持原位。切换不下载其他电脑或云端独有的记录。在「对话与项目 → 查看路径」可核对当前使用的目录。某些加密上下文只能由原服务商或账号继续处理。遇到此类提示，请切回原通道和账号续聊。

### 原版有完整回复，旧启动器里只有第一句话

1. 保留两边的目录。先在原版 Codex 里找一条已知的长对话和一条分支，记下项目位置，再完全退出桌面端。
2. 从本版选择账号并启动。打开相同项目和对话，核对开头、中间、最后几轮回复及分支里的前文。原目录中已有的对话无需从旧启动器导入。
3. 在「对话与项目 → 本机对话」可搜索当前通道最近的未归档本机记录，最多 2,000 条。选择一条打开时会使用你选定的账号。能否显示或打开仍受 Codex 版本、账号和工作区权限影响。
4. 如果项目、回复或分支仍不全，请核对启动器使用的 `CODEX_HOME` 与原版是否一致，并检查项目路径是否可访问。查看是否提示文件被占用、缺少本地记录或分支缺少父对话。反馈时提供程序版本、当前通道及统计数字即可，请勿发送对话原文、数据库、登录文件或密钥。

### 只在旧版启动器里有的记录

完全退出 Codex，在「启动与账号」选好账号，再点击「对话与项目 → 从旧版迁移 → 导入记录」。确认后先应用所选通道，再读取旧启动器的 `Official`、`Relay` 及仍登记在本机的 `Profiles` 目录。这项迁移需手动触发。

- 只向原 Codex 目录添加缺少的对话。**同编号记录以原 Codex 目录为准，即使旧副本更长也不替换或拼接。** 如果两边曾分别续写，或共用目录已有残缺记录，请保留旧目录，以便核对。
- 不导入旧版的登录凭证、项目侧栏设置或目录信任。只在旧版创建的项目可能需要在 Codex 里重新打开对应文件夹。项目内容仍在磁盘原处。
- 导入时使用已安装的 Codex 在本机核对可识别的分页历史。分支需要可验证的父记录。遇到冲突、缺少父记录或格式不兼容时，无法保证补齐消息。已导入的对话在还原通道后保留。

### 文件变更、备份和还原

| 位置 | 用途 |
| --- | --- |
| Codex 目录的 `config.toml` | 切换官方或 AI Whale 通道。AI Whale 以本机授权助手获取服务凭证。 |
| Codex 目录的对话文件、SQLite 索引和本地状态 | 复用原有消息索引。Rust 组件更新通道标识并检查目录记录。只有可识别的普通文件头会进行等长替换，保留分页、分支的字节位置。压缩文件及无法等长更新的文件保留原件。 |
| Codex 目录的 `backups_state\provider-sync` | 历史组件在变更前按需备份索引、相关状态和原始文件头，记录未完成任务。保留最近五份已完成的本工具备份及待恢复记录。 |
| `%LOCALAPPDATA%\AIWhale\Launcher` | 测试版、正式版、安装版及便携版共用本机设置和设备授权。`channel-*.dpapi` 保存对应目录的通道配置备份和切换状态。配置备份与设备凭证由当前 Windows 用户的 DPAPI 保护。 |

「已扫描」记录数、「已调整」文件数和「更新索引」行数反映同步工作量，无法据此确认每轮消息是否完整。历史备份可能包含敏感信息，且不包含全部对话正文。请保护本机 Windows 账号和文件访问权限，重要数据另做完整备份。

**还原通道**时先退出 Codex，点击「对话与项目 → 还原设置」。启动器会检查中断的切换，移除自己的通道配置，恢复官方通道并保留后续对话和项目。还原不会用旧数据库覆盖当前记录，也不撤销新登录、旧版导入、换组、充值、语言或插件操作。退回旧版后，旧版仍打开其独立目录，可能看不到在本版中新建的对话。

**遇到中断或冲突**时请先关闭其他写入工具。提示切换中断时，按提示还原设置。若另一个工具有未完成的任务，请先由该工具处理。发现第三方提供商、分离的 SQLite 目录、网络路径、链接或无法安全验证的配置时，切换可能停止。请保留文件，核对原版 Codex 的配置。避免在程序运行时删除锁、数据库或备份。

**卸载**会保留 Codex 和启动器的本机数据。转交电脑前请还原通道、撤销设备授权，并在 Codex 中退出官方登录。

## 本机工具与更新

- **界面汉化**　在「本机工具」点「设为中文」，重启 Codex 后生效。可恢复原语言。手动选择其他语言后可点「保留更改」。翻译覆盖范围由桌面端版本决定。
- **插件市场修复**　先点「开始检测」。确认后下载 [OpenAI 插件目录的指定版本](https://github.com/openai/plugins/tree/9eb71b6f05d57134d5f7ec35875f9e6bf0338eb4)，校验 SHA-256 和清单，再由 Codex CLI 检查。原目录保留在 Codex 目录的 `.tmp/whale-before-*`，验证失败会尝试恢复。只刷新受信任的 Git 来源。修复不自动安装插件，仍须满足账号和工作区的权限要求。
- **启动器更新**　启动时及每 6 小时检查 GitHub 正式版，也可点击版本号检查。确认下载后验证更新清单签名和包的 SHA-256，再打开下载文件夹。请退出旧版后安装或解压。启动器尚无 Windows Authenticode 代码签名，系统可能显示未知发布者。手动下载时可在 PowerShell 运行 `Get-FileHash -Algorithm SHA256 文件路径` 并与配套 `SHA256SUMS.txt` 核对。

## 从源码构建

使用本次构建配套的 `AI-Whale-Launcher-0.2.0-source.zip`，解压并在含 `build.ps1` 的目录打开 PowerShell。也可使用[项目仓库](https://github.com/kun905/ai-whale-launcher-open)中对应版本的源码。构建前检查 `src/Build.cs` 中的版本。

需 Windows x64、PowerShell 7.4 或更新版本、.NET Framework 4.8、WebView2、支持 Rust 2024 edition 的 Windows x64 Rust 工具链和能编译 SQLite 与 Zstandard 的 C 工具链。使用 GNU 工具链时，先按 [native/README.md](native/README.md) 配置编译器与链接器。C# 部分使用系统自带的 64 位 .NET Framework 编译器。

```powershell
# 构建内嵌的 Rust 历史组件、启动器、测试和两种包
pwsh -NoProfile -File ./build.ps1

# 只编译和运行基础测试
pwsh -NoProfile -File ./build.ps1 -TestOnly
```

首次构建通过锁文件获取 Rust 依赖，并下载指定版本的 WebView2 SDK、Tomlyn、Json.NET、Zstandard 和 NSIS。构建脚本校验下载包的哈希，支持用 `-Cache` 指定这些下载包的缓存目录。运行文件位于 `build/app`，安装包、便携包和校验清单位于 `dist`。

源码构建默认不签署更新清单。`resources/update-public.xml` 只含验证公钥。自行发行时请修改更新地址、源码链接和验证公钥，使用自己的签名密钥。`tools/Sign.ps1` 可使用 Windows 密钥容器签名。请勿提交私钥或设备数据。

### 测试

```powershell
cargo test --release --locked --manifest-path ./native/Cargo.toml

# 浏览器布局测试使用模拟账号，需 Chrome 和 Node.js
npm install --no-save --package-lock=false playwright-core
node ./tests/ui.cjs

# 在构建后运行，涉及 Codex 的测试需先安装桌面端
./build/app/Suite.exe accounts
./build/app/Suite.exe shared
./build/app/Suite.exe legacy
./build/app/Suite.exe timeline
./build/app/Suite.exe tools
./build/app/Suite.exe language
./build/app/Suite.exe projects

# 可选测试，按本机实际位置替换路径
./build/app/Suite.exe recognize 'D:\Codex\app\ChatGPT.exe'
./build/app/Suite.exe history-route --desktop 'D:\Codex\app\ChatGPT.exe'
./build/app/Suite.exe msix-check 'D:\Downloads\Codex-x64.msix'
```

`accounts` 使用模拟账号流程，`shared` 检查共享目录切换与还原，`legacy` 检查旧目录导入。`timeline` 和 `history` 系列保留旧版分页、分支与冲突回归测试。`market-online` 会下载公开插件目录。`tests/Packages.ps1` 会临时安装、启动和卸载启动器，需要对应的已签名清单，建议在干净的测试环境运行。测试请使用隔离的临时目录。不要对日常使用的 Codex 数据目录直接运行历史组件。

## 开源与致谢

本版采用 [GNU AGPL v3.0](LICENSE)。从 [Codex++ 2.9.16](https://github.com/BigPizzaV3/CodexPlusPlus/tree/65938ce359fd35f09d85bab198020d4157adbc2c) 提取管理器的侧栏、布局、样式及动效，直接编译其 Rust 服务商同步与恢复代码，适配到 AI Whale 的 .NET Framework 和 WebView2 宿主中。官方登录与多账号操作调用本机 Codex app-server。安装管理沿用 [Codex App Manager](https://github.com/Wangnov/Codex-App-Manager) 的相关实现。具体版本、改动和依赖许可见 [NOTICE.md](NOTICE.md)、[历史组件说明](native/README.md) 和 [licenses](licenses)。

AI Whale 是独立第三方项目，与 OpenAI 或 Microsoft 无隶属关系。Codex 应用和插件由各自的提供方分发。
