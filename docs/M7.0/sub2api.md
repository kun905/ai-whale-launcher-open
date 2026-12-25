# M7.0 · sub2api 图片接口核验

**结论**　启动器可以通过本机 MCP 调用 sub2api 的图片接口。现有启动器凭证没有图片权限，M7.1 需要增加设备级图片授权。管理端 `/api/v1/mcp` 提供账号、密钥、用量等工具，当前目录中没有生图工具，启动器无需注册这组管理权限。

**核验范围**　sub2api 本地快照 `14ad30f666913439c503fa433fc3375a4d1a16c8`，`backend/cmd/server/VERSION` 为 `0.2.30`，`git describe` 为 `v0.2.30-48-g14ad30f66691`。Windows x64、Go 1.27.5，离线运行仓库现有单元测试，**41 项顶层测试全部通过**。用例使用内存存储、模拟上游及本机测试服务器。未连生产、未真实生成图片、未扣费。下列路径均相对于该网关仓库的 `backend/`。

## 接口与数据

| 请求 | 输入 | 返回及处理 |
|---|---|---|
| `POST /v1/images/generations` | JSON，`model`、`prompt`，可带 `size`、`quality`。首版每次一张，关闭流式 | 同步成功读取 `data[].b64_json` 或 `data[].url` |
| `POST /v1/images/edits` | 参考图用 multipart/form-data，`image` 文件字段加 `model`、`prompt`。只发送当前任务选中的图片 | 同步返回与生成一致。单元测试也覆盖 JSON 的 `images[].image_url`，首版无需开放任意远程地址 |
| `POST /v1/images/generations/async`、`POST /v1/images/edits/async` | 同对应同步请求，禁止流式 | HTTP 202，持久化 `task_id`，初始状态 `processing`，按 `Retry-After` 轮询，当前为 3 秒 |
| `GET /v1/images/tasks/{task_id}` | 固定网关地址与提交时的任务身份 | 查到任务时 HTTP 200，必须再看 `status`。处理中继续查，成功读取 `result.data[].url`，失败读取 `error` 与 `http_status` |

异步成功应以 `result.data` 数组为准，顶层 `image_url` 是首张链接。启用对象存储时，网关把上游返回的图片转存并移除 Base64。下面是省略非关键字段的结构示例，链接为占位符。

```json
{"status":"completed","http_status":200,"result":{"data":[{"url":"https://example.invalid/image.png"}]}}
```

同步图片转发测试覆盖 `gpt-image-2` 的生成和 multipart 编辑。构造 Responses 请求的测试还覆盖 `gpt-image-2.5-sunburst`、`gpt-image-2.5-flare` 的生成和编辑。这些结果不证明线上三个模型对任何特定用户开放。

## M7.1 的实现边界

1. **授权按用途分开。** 现有 5 分钟启动器凭证仅允许 `POST /v1/responses`、`POST /v1/responses/compact` 和 `GET /v1/models`。保留此限制。新图片凭证只放行上表所需方法和路径。服务端校验用户、设备、撤销状态、可用分组、图片权限、模型及计费资格。保持当前对话分组不变。
2. **先确定提交方式。** 单任务异步接口默认关闭，需可用的对象存储与任务存储。异步提交在未启用或平台不支持时可返回 404。网关当前允许 OpenAI、Grok 平台的图片分组，首版只接已验证的 OpenAI 图片渠道。建议在提交前探明能力，异步不可用时可预先选择同步。发出请求后不因超时、404 或转存失败再投递另一条生图请求。
3. **保留任务身份。** 查询须匹配原用户 ID 和原 API Key ID，另一把同用户的密钥也会得到 404。短期凭证续期后应解析到同一计费身份。普通查询中间件免重复计费检查，现有启动器的密钥解析仍会检查额度，须覆盖生成耗尽余额后查询成功的场景。默认执行上限 30 分钟，任务每次状态更新后默认保留 24 小时，实际以 `expires_at` 为准。
4. **避免重复扣费。** 当前每次异步创建都会生成新任务 ID，未见按客户端请求号去重。M7.1 应在付费提交前原子登记用户、设备、请求号及参数摘要，重复提交相同请求返回原任务，冲突参数拒绝。提交响应丢失时凭请求号找回任务，已有任务只查询。转存失败可能发生在上游生成完成之后，需要核对账单，不能假设一定未收费。

**上线前尚需验证**　部署版本、允许的图片分组与模型、异步存储状态、实际结果下载权限和费用。使用专用测试账号核验单张生成、参考图编辑、超时找回、续期查询、撤销拒绝及只扣一次。个人 Skill 的[真实接口调用结果](README.md)单独记录，未执行启动器设备账号的线上验收。

## 离线复现

在同一提交的 `backend/` 下使用 PowerShell，需本机已有 Go 1.27.5 和模块缓存。测试统计按顶层用例去除子测试，`service` 35 项、`handler` 5 项、`server/middleware` 1 项。

```powershell
$go = (Get-Command go -ErrorAction SilentlyContinue).Source
if (!$go) { $go = Join-Path $env:USERPROFILE 'go\pkg\mod\golang.org\toolchain@v0.0.1-go1.27.5.windows-amd64\bin\go.exe' }
$env:GOPROXY = 'off'
$env:GOTOOLCHAIN = 'local'
$env:GOWORK = 'off'
$env:GOFLAGS = '-mod=readonly'
$argsRegex='^Test(LauncherSignedScopesAndExpiry|AsyncImage(EnablesWithoutRestart|Handler.*)|IsAsyncImageTaskRead|ImageTaskService.*|ImageResultUploader.*|OpenAIGatewayService(ParseOpenAIImagesRequest_.*|ForwardImages_APIKey(Generation|Edit)UsesConfiguredV1BaseURL)|OpenAIImagesRequestModerationBody_.*|OpenAIImagesResponsesDriverAndImageModels|GPTImage25And26(AccountModelPermissions|PricingDoesNotUseLegacyImageRates))$'
$summary = & $go test -tags unit -p 2 -count=1 -json -run $argsRegex ./internal/service ./internal/handler ./internal/server/middleware | ConvertFrom-Json | Where-Object { $_.Test -and $_.Test -notmatch '/' -and $_.Action -in 'pass','fail','skip' }
if ($LASTEXITCODE -ne 0) { $summary | Where-Object Action -eq 'fail';throw '网关用例未通过' }
$summary | Group-Object Package,Action | Select-Object Name,Count
```

核对入口见 `internal/server/routes/gateway.go:270–275`、`internal/managementmcp/catalog.go:85`、`internal/service/whale_launcher.go:363–427`、`internal/handler/openai_images.go:98–147`、`internal/handler/image_task_handler.go:51–194`、`internal/service/image_task.go:153–255`、`internal/server/middleware/api_key_auth.go:182–184`，以及仓库根目录 `docs/ASYNC_IMAGE_TASKS.md`。
