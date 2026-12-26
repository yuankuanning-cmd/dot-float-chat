# DotFloatChat 多 Agent 异步队列协作指南

本文档用于指导其他 AI Agent（如 Antigravity、Claude、Codex、Cursor 等）通过本机运行的 `DotFloatChat` 桌面端，安全、可靠地向云端 Dot 自动派发任务、高优插队、监测运行状态，并彻底避免云端工作区重置导致的源码丢失。

---

## 1. 核心数据目录与文件契约

`DotFloatChat` 运行时的数据目录为：

```text
%APPDATA%\DotFloatChat\
```

目录内有三个核心协作文件：

| 文件名 | 权限 | 用途说明 |
|---|---|---|
| `queue.json` | **只读** | 当前待发队列与发送设置（`SendMode`、`IntervalMinutes`、`IdleBufferSeconds`、`IsPaused`、`Items`）。**严禁在 `DotFloatChat.exe` 运行时直接改写**（进程内存会覆盖你的修改）。 |
| `inbox.json` | **热入队接口** | 外部 Agent 写入任务的标准入口。`DotFloatChat` 每 **1 秒**自动轮询消费并删除该文件；若 JSON 格式错误，会重命名为 `inbox.json.error`。 |
| `state.txt` | **只读遥测** | 每秒刷新的实时状态快照，记录 `busy`、`detail`、`idleSec`、`quietSec`、`waiting`、`sawBusy`、`count`、`mode`、`buf`，用于精准排障。 |

---

## 2. `inbox.json` 协议格式

支持两种 UTF-8（无 BOM）JSON 载荷：

### 2.1 简洁追加（保留原队列，追加到队尾）
```json
[
  "任务 1 正文...",
  "任务 2 正文..."
]
```

### 2.2 完整控制对象（支持追加、高优插队、原地修改）
```json
{
  "ClearExisting": false,
  "PauseAfterIngest": false,
  "Items": [
    "任务 1 正文...",
    "任务 2 正文..."
  ]
}
```

- `ClearExisting: false`：把 `Items` 追加到当前队列末尾；
- `ClearExisting: true`：用 `Items` 整体替换当前待发队列（**插队到队首**或**修改队列中未发条目**时使用：必须先只读 `queue.json` 取出原 `Items`，合并后再整体写回，绝不丢失原队列）。

---

## 3. 标准操作 SOP（Windows PowerShell）

> **铁律**：必须采用**原子写入**（先写 `inbox.json.tmp` → 再重命名为 `inbox.json`），防止 `DotFloatChat` 在写入半截时读到残缺 JSON。

### 3.1 只读检查当前队列与实时状态
```powershell
$dir = "$env:APPDATA\DotFloatChat"
Get-Content "$dir\state.txt" -ErrorAction SilentlyContinue
$q = Get-Content -Raw -Encoding UTF8 "$dir\queue.json" | ConvertFrom-Json
Write-Output "Mode=$($q.SendMode) IdleBuffer=$($q.IdleBufferSeconds)s IsPaused=$($q.IsPaused) Count=$($q.Items.Count)"
for ($i = 0; $i -lt [Math]::Min(5, $q.Items.Count); $i++) {
  Write-Output ("#{0}: {1}" -f ($i + 1), (($q.Items[$i].Text -split "`n")[0]))
}
```

### 3.2 追加新任务到队尾
```powershell
$ErrorActionPreference = 'Stop'
$dir = "$env:APPDATA\DotFloatChat"
$newTasks = @(
  "【Wave X · 1/2】任务标题`n`n正文...",
  "【Wave X · 2/2】任务标题`n`n正文..."
)
$payload = [ordered]@{
  ClearExisting    = $false
  PauseAfterIngest = $false
  Items            = $newTasks
}
$json = $payload | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText("$dir\inbox.json.tmp", $json, [System.Text.UTF8Encoding]::new($false))
Move-Item -Force "$dir\inbox.json.tmp" "$dir\inbox.json"

# 验证消费成功
Start-Sleep -Seconds 2
if (Test-Path "$dir\inbox.json.error") { throw "inbox.json 解析失败" }
if (Test-Path "$dir\inbox.json") { throw "inbox.json 未被消费，请检查 DotFloatChat 是否运行中" }
$q2 = Get-Content -Raw -Encoding UTF8 "$dir\queue.json" | ConvertFrom-Json
Write-Output "入队成功，当前总数: $($q2.Items.Count)"
```

### 3.3 高优插队到队首（不丢原队列）
```powershell
$ErrorActionPreference = 'Stop'
$dir = "$env:APPDATA\DotFloatChat"
$q = Get-Content -Raw -Encoding UTF8 "$dir\queue.json" | ConvertFrom-Json
$existing = @($q.Items | ForEach-Object { $_.Text })

$urgentTask = "【高优插队】紧急修复任务正文..."

$payload = [ordered]@{
  ClearExisting    = $true
  PauseAfterIngest = $false
  Items            = @($urgentTask) + $existing
}
$json = $payload | ConvertTo-Json -Depth 5
[System.IO.File]::WriteAllText("$dir\inbox.json.tmp", $json, [System.Text.UTF8Encoding]::new($false))
Move-Item -Force "$dir\inbox.json.tmp" "$dir\inbox.json"

Start-Sleep -Seconds 2
$q2 = Get-Content -Raw -Encoding UTF8 "$dir\queue.json" | ConvertFrom-Json
Write-Output "插队成功，当前总数: $($q2.Items.Count)，队首: $(($q2.Items[0].Text -split "`n")[0])"
```

---

## 4. 任务拆解与防丢盘铁律（必须遵守）

云端工作区存在断连重挂载、会话不沿用、磁盘写满等风险，派发代码任务必须严格遵守以下 5 条原则：

1. **小粒度、单目标**：
   - 每条任务只聚焦 **1 个明确主题**（预计 Dot **10–25 分钟**能改完、验完、推完）；
   - **严禁**把 5–10 个不相关需求塞进同一条消息，否则质量会显著下降。
2. **每条开头强制「基线自检 + 重连自愈」**：
   - 指定固定独立工作目录（如 `~/project-work`）；若云端重连导致目录消失，授权直接从远端目标分支重新克隆；
   - 每次动工前先执行 `git fetch origin && git pull --ff-only` 对齐远端，发现意外脏文件立即停手汇报。
3. **每条末尾强制「一包一提交一推送」**：
   - 验收通过后**立即 `git commit` 并 `git push`**，并在回复最后一行输出固定回执：`PUSHED: <7位commit> | <变更文件数>`；
   - **严禁**跨多条任务积压未推送改动；这样即使云盘随时重置，最大损失也永远 ≤ 当前这 1 条。
   - **前提**：确保云端终端已完成 `gh auth login` + `gh auth setup-git`（私有库不可仅靠网页连接器）。
4. **分波收尾清盘（防磁盘写满）**：
   - 每隔 4–6 条（一个 Wave 结束），在最后一条任务末尾要求清理临时验证归档与可重建缓存（严禁删源码与 `.git`），防止云盘爆满诱发异常。
5. **明确的量化验收标准**：
   - 写清具体要跑的测试命令、数值误差门槛或 UI 断言，不允许模糊口号；涉及 UI 改动时，要求在真实渲染环境（含高分屏 DPI > 1）下验证，不只靠 jsdom。

---

## 5. 可直接复用的标准任务模板

```text
【Wave X · k/N｜主题标签】一句话明确标题

【前置基线自检（必须先执行）】
1. 进入独立工作目录 ~/repo-work（严禁触碰旧备份路径）；若云端重连导致目录不存在，直接从 GitHub 克隆 <branch> 到 ~/repo-work。
2. 执行 git fetch origin && git pull --ff-only 对齐远端，确认 git status 干净；若有意外脏文件立即停手汇报。

【任务内容（小而精，只做这一项）】
1. 具体要求 1（精确到模块/文件与最终定案）；
2. 具体要求 2。

【验收标准】
- 必须通过的具体命令、测试集与量化门槛。

【强制收尾与防丢盘（必须执行）】
- 更新当天工作记录/设计笔记；
- 立即 git add、git commit 并 git push origin <branch>，禁止把未推送改动带入下一条；
- 回复最后一行必须严格输出：PUSHED: <7位commit> | <变更文件数>
```

---

## 6. 推荐发送模式与排障方法

- **推荐配置**：`模式：空闲即发（smart）` + `缓冲：60–90 秒`；
  - 缓冲时间用于过滤 Dot 在两次工具调用之间的短暂状态切换，避免抢发打断当前任务；
  - `DotFloatChat` 综合检测：可见停止按钮、`.result-streaming`、顶部 `Dot ›` 胶囊状态文字行、`Dot` 文字正下方运行图标，以及页面 DOM 文本静默时长。
- **排障流程（禁止盲猜）**：
  1. 读取 `%APPDATA%\DotFloatChat\state.txt`，直接查看 `busy`、`detail`、`idleSec`、`quietSec`、`waiting`、`count`；
  2. 对照 `git log` / GitHub 远端最新提交时间，确认 Dot 是否确实已推送；
  3. 检查 `queue.json` 中的 `IsPaused`、`SendMode` 与 `Items[0]`，确认未误暂停或误入空队列。
