# M7.0　AI Whale 生图接口与 Codex 验证

2026-12-24 · Windows x64 · 启动器 v0.3.3，基线 `7579951` · 桌面包 `26.1218.6710.0`，内核 `codex-cli 0.180.0-alpha.5.1`

**可以进入 M7.1 开发设备生图授权。** 已确认中转站能够完成生图及连续编辑，Codex 可以在授权后收到本地 MCP 的图片结果。两段分别验收。没有向正式启动器写入工具，未发布新版。普通启动器用户还没有图片凭证。

## 实图核验

| Flare 生成 | Sunburst 编辑 | GPT Image 2 继续编辑 |
| --- | --- | --- |
| ![小鲸鱼与太阳](sun.png) | ![改为弯月](moon.png) | ![添加三颗水滴](drops.png) |
| 25.25 秒 | 71.60 秒 | 94.85 秒 |
| 2,571,946 字节 | 2,551,646 字节 | 2,425,269 字节 |
| `4FA7D09CAA6A2F57` | `E71CD3EEE60D4413` | `376EBA81F88C8C72` |

使用获授权的个人 `aigcwhale-imagegen` Skill 访问 `sub.aigcwhale.top`。模型列表有全部三个名字。上表是返回结果的本地预览、单次端到端耗时与原始 PNG 的 SHA-256 前 16 位。三张均为 1536×1024。原图及 Skill 的清单保留在本机忽略目录 `artifacts/M7.0/`，清单中的本机路径不随源码交付。

- 第一张使用 `gpt-image-2.5-flare` 的 `/v1/images/generations`。第二张使用 `gpt-image-2.5-sunburst` 的 `/v1/images/edits`，以第一张为参考。第三张用 `gpt-image-2` 的编辑接口，以第二张为参考。人工核对了太阳、月牙和三颗水滴，主构图保留，纸纹与局部形状有变化。未测试蒙版、透明背景或逐像素保持。
- 另一次 `gpt-image-2` 1024×1024 方图生成遇到网络错误，未取得图片或任务号，**扣费状态未知，没有重发**。随后仅对 Skill 子进程设置目标站点直连，模型查询和上表三次请求均成功。没有更换服务商或改系统网络配置，也未确认第一次故障的根因。
- 合计发起 4 次可能计费的请求，3 次取得结果。没有查账或验证实际单价。单次样本无法给三个模型排速度、质量或成本名次。账号权限和模型可用性以后端回执为准。

## Codex 核验

本机 [测试程序](../../tests/m70/probe.py) 在独立临时目录启动系统安装的 Codex app-server。真实环节包括工具发现、审批请求、stdio 通信、工具结果、文件字节比较和 `thread/read`。Responses 使用回环地址的脚本化回复，MCP 使用[本地回放程序](../../tests/m70/fixture.py)。回放只读事先选定的 PNG，不持有真实凭证，不发起生图。

| 检查 | 本机观察 | 对实现的要求 |
| --- | --- | --- |
| 暴露工具 | `whale1` 请求包含 `mcp__ai_whale_image` 命名空间，三个工具可见 | 先依靠工具说明。真实模型自动选择率待测 |
| 审批 | `on-request` 出现工具审批。测试端同意后执行，拒绝时返回失败且未写图。禁止审批的探索测试也出现拒绝 | 保留客户端审批，不全局改成自动放行 |
| 原图直接内嵌 | 2.57 MB 的图片在工具完成事件里被截短，Base64 含省略号 | 先保存原图，再返回路径和预览 |
| 较大的预览 | 88,177 字节的 PNG 在实时事件可读，历史回读时仍被截短 | 预览限 36 KiB，完整结果 JSON 预算 56 KiB。此为项目选择，不是通用协议上限 |
| 受限预览 | 三张预览分别为 21,465、22,240、23,460 字节。原图逐字节一致，回读保留预览和 Markdown 路径 | 原图和预览职责分开，不能依赖聊天记录找回已被用户删除的文件 |
| 回传与展示 | 该配置下，模拟模型收到任务及路径文本，未见 `data:image/`。回复中的图片链接可从历史读回，事件类型是 `mcpToolCall` | 返回本地 Markdown 图片路径。未实测桌面窗口渲染、官方动画或原生图片卡片，不能把工具预览等同于模型已看图 |
| 编辑与查询 | app-server 直接调用测试工具，先返回 pending，再查两次得到同一路径，没有重复文件 | 已验证客户端能传递任务号，生产服务须另测去重与扣费 |
| 拒绝输入 | 未知任务、未知参考图、相对路径、空提示词、未知模型、额外端点字段全部失败 | 在本机助手和服务端分别校验，不能只依赖工具声明 |

[网关源码和 41 项离线用例](sub2api.md)单独核对了现有 sub2api 实现。未使用管理型 MCP，也未证明线上异步存储已启用。M7.1 前不把个人 Skill 的成功记为启动器账号的成功。

## 离线复测

在启动器仓库根目录用 PowerShell 执行。依赖已安装的 Windows Codex、Python 3 和系统 .NET Framework 4.x 编译器。默认回放随仓库的两张预览。测试输出在独立临时目录，结束自动清理。不要传入敏感图片。

```powershell
$cli = Join-Path (Get-AppxPackage OpenAI.Codex).InstallLocation 'app/resources/codex.exe'
$python = Join-Path $HOME '.cache/codex-runtimes/codex-primary-runtime/dependencies/python/python.exe'
if (!(Test-Path -LiteralPath $python)) { $python = (Get-Command python.exe).Source }
& $python -B tests/m70/probe.py $cli
if ($LASTEXITCODE) { throw '工具回放失败' }
& $python -B tests/m70/probe.py $cli --decline
if ($LASTEXITCODE) { throw '拒绝审批回放失败' }
```

可追加 `--original <第一张本地PNG> --edited <第二张本地PNG>`，用可信的实际大图验证缩略及回读。测试的短等待时间、必需启动和模拟审批只作用于临时目录。没有后台定时器和真实消费命令。

**下一步**　按[接口设计与放行条件](design.md)开发 M7.1。正式版需要实测设备登录、真实模型选择、桌面预览、账号切换、撤销、退款与整笔账单。
