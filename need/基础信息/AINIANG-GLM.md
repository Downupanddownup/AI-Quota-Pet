# 多 AI 娘桌宠（暂名：AI-Girls-Pet）需求规格书
> 版本：v0.1 · 性质：**个人自用项目，不发布、不收费、不对外分发**
> 本文档自包含，实现者无需其他背景资料。
---
## 1. 项目目标
做一个 Windows 桌面宠物程序，整合多家 AI 的拟人化形象（Kimi 娘、GPT 娘、DeepSeek 娘/"大肥鱼"等），并实现两个核心能力：
1. **切窗口自动换形象**：用户切到某家 AI 的窗口/进程时，桌宠自动变成对应的形象。
2. **额度/余额展示**：桌宠显示当前对应 AI 的剩余额度或 API 余额，额度变化时有演出效果。
### 1.1 约束与原则（重要）
- **自用优先**：不为分发设计。无需安装器、无需法律合规处理、无需多用户配置。
- **模块解耦**：各 AI 的取数逻辑是独立模块，任何一家挂掉不影响其他功能和桌宠本体。
- **零依赖优先**：优先使用系统自带运行时（PowerShell 5.1 + 内嵌 C#，或单文件 Python）。绿色免安装是硬指标。
- **隐私自守**：即使自用，token 也只在内存使用，不写入日志文件；所有对 AI 平台的请求仅限只读的额度查询接口。
---
## 2. 核心机制一：窗口切换检测（事件驱动，非轮询）
### 2.1 技术方案
使用 Win32 事件钩子监听前台窗口变化，**禁止轮询**：
```
API: SetWinEventHook(
    eventMin = EVENT_SYSTEM_FOREGROUND,   // 值 = 4
    eventMax = EVENT_SYSTEM_FOREGROUND,
    hmodWinEventProc = IntPtr.Zero,
    pfnWinEventProc = <回调函数>,
    idProcess = 0, idThread = 0,          // 全局监听
    dwFlags = WINEVENT_OUTOFCONTEXT       // 不注入 DLL，回调在本进程执行
)
```
回调被触发时：
1. `GetForegroundWindow()` → 前台窗口句柄
2. `GetWindowThreadProcessId(hwnd)` → 进程 ID
3. `Get-Process -Id <pid>` → 进程名
4. 查映射表 → 命中则切换桌宠形象；未命中则保持当前形象
### 2.2 进程/窗口 → 形象映射表
映射表放配置文件，用户可自行增删。默认值：
| 匹配条件（进程名或标题关键词） | 形象 |
|---|---|
| `kimi`（含 kimi.exe / Kimi Code 终端窗口标题） | Kimi 娘 |
| `deepseek` / `dsh` / 标题含 `DeepSeek` | 大肥鱼（DeepSeek 娘） |
| `chatgpt` / `codex` / `cursor`（按需） | GPT 娘 |
| 其他 | 保持当前形象不变 |
**匹配优先级**：进程名 > 窗口标题关键词（标题会变，进程名不会）。
**手动覆盖**：注册一个全局快捷键（建议 `Ctrl+Alt+D`）循环切换/指定形象。窗口匹配负责"自动跟随"，手动切换负责兜底（例如用户在聚合工具里用 DeepSeek 时，进程名不匹配，需手动指定）。
---
## 3. 核心机制二：额度取数 Provider 抽象
### 3.1 统一数据模型
所有 Provider 对外只吐标准读数：
```json
{
  "provider": "kimi",
  "ok": true,
  "readings": [
    { "type": "ring",  "label": "5h",   "used": 0.58 },
    { "type": "bar",  "label": "月",   "used": 0.32 }
  ]
}
```
```json
{
  "provider": "deepseek",
  "ok": true,
  "readings": [
    { "type": "balance", "label": "白饭钱", "remaining": 23.45 }
  ]
}
```
读数 `type` 枚举：`ring`（环形进度）、`bar`（线性进度）、`balance`（金额数字）。
失败时 `ok: false`，渲染端显示离线态（平板显示 `--` + "登录 xxx"），不抛异常。
### 3.2 Provider 各自实现要点
#### Provider: Kimi（订阅制）
参考开源项目 Kimi-Quota-Pet（github.com/Downupanddownup/Kimi-Quota-Pet）的实现思路：
- 优先读本地 Kimi Code OAuth 登录态：`%USERPROFILE%\.kimi-code\credentials\kimi-code.json`
  - `access_token` 剩余有效期 > 60s 直接用
  - 快过期时用 `refresh_token` POST `https://auth.kimi.com/api/oauth/token`（表单编码）换新
  - 换到新 token 时**原子写回**该 json 文件（仅当文件内容未被并发修改时写回）
- 拿 token 后 GET `https://api.kimi.com/coding/v1/usages`（Bearer 认证），一次响应包含月面板额度、月度重置时间、5h 环百分比、额外额度钱包
- 兜底：本机装有 Kimi 桌面版时，回退读桌面版登录态的额度接口
- 再兜底：支持环境变量 `DSHPET_KIMI_TOKEN` 显式覆盖（调试用）
#### Provider: GPT/Codex（订阅制）
参考开源插件 dsh-gpt-niang（github.com/Deepsleep-one/dsh-gpt-niang）的思路：
- 读取本地 OpenAI Codex 登录凭据（如 `%DSH_HOME%\.credentials.yaml` 中的 key，或 Codex 桌面端登录态）
- 直连 ChatGPT 后端取额度：5 小时窗口用量、周上限、模型级可用性、积分与附加额度池
- 令牌处理仅在本机进程内完成，不经过浏览器
#### Provider: DeepSeek（API 计费制）
三家中最简单，**用官方开放平台接口，无需任何逆向**：
```
GET https://api.deepseek.com/user/balance
Authorization: Bearer <API key>
```
返回总余额、赠送余额、充值余额。API key 从配置文件读取。
**刷新策略差异**（按 Provider 类型区分）：
| Provider 类型 | 触发时机 |
|---|---|
| 订阅制（Kimi/GPT） | 形象切换命中时查一次 + 每 5 分钟后台静默查一次 |
| API 制（DeepSeek） | 形象切换命中时查一次 + 每 10 分钟后台查一次 |
API 制没有逐笔扣费推送，不做实时扣费动画；余额有变动时播一次"吃了一口饭"演出即可。
---
## 4. 角色与演出设计
### 4.1 形象素材
- 素材目录 `assets/<角色名>/`，每角色至少 4 张差分（同尺寸、五官位置对齐，跨图切换不跳，对齐误差 ≤ 1px）：
  1. 常态
  2. 扣费忍痛（订阅制）/ 余额下降（API 制）
  3. 见底（剩余 < 阈值）
  4. 离线（读不到数据）
- 每角色一张 `meta.json`：素材声明、警告阈值（订阅制默认剩余 5%，API 制默认余额 ¥5，可改）。
### 4.2 人设差异化（按各自社区梗实现文案与演出）
| 形象 | 展示内容 | 人设要点 |
|---|---|---|
| Kimi 娘 | 月额度条 + 5h 环 | 温柔报数，扣费时红闪 + 抖动 + 打击音 + 头顶飘 `-0.01%` |
| GPT 娘 | 5h 窗口 + 周上限 | 同订阅制演出，可复用 Kimi 的扣费框架 |
| 大肥鱼 | 钱包余额 ¥xx.xx（标签"白饭钱"） | 余额下降抱碗"吃一口"；见底时慌张示弱、主动认错（对应"算力不足会示弱"的社区人设） |
### 4.3 通用演出规则
- 额度下降 → 红闪 + 抖动 + 音效（音量五档可关）
- 离线 → 静态提示图 + 仅播一次提示音，不反复轰炸
- 切换形象 → 0.2s 淡入淡出过渡，不闪跳
---
## 5. 桌宠外壳
- 无边框、置顶、点击穿透关闭的透明悬浮窗，默认右下角（454×454）
- 左键拖动，松手吸附回角落（角落可选：左下/右下/不吸附）
- 右键菜单：立即刷新 / 手动切换形象 / 尺寸三档（340/454/624）/ 声音 / 退出
- 状态持久化到 `state.ini`（角落、尺寸、音量、形象、夜间时段），重启恢复
- 夜间换脸（23:00–06:00 常态换"担忧"差分）为可选加分项，非 MVP 必须
---
## 6. 里程碑
| 阶段 | 内容 | 验收标准 |
|---|---|---|
| **M0 骨架** | 事件钩子 + 映射表 + 单形象切换 | 切记事本↔浏览器，桌宠在两张图间切换，CPU 占用≈0 |
| **M1 三 Provider 取数** | 三个独立脚本，各自打印标准 JSON 读数 | 三家读数均能拿到；某家断网不影响其余 |
| **M2 桌宠整合** | 悬浮窗 + 读数渲染 + 演出 + 右键菜单 | 三形象各自正确显示读数，扣费演出可触发 |
| **M3 打磨** | 手动覆盖快捷键、状态持久化、音量、离线态 | 全部走查通过 |
**每阶段结束停下等待人工确认，再进入下一阶段。**
---
## 7. 已知风险与预置对策
| 风险 | 对策 |
|---|---|
| Kimi/GPT 接口变更 | Provider 模块化 + `ok:false` 降级到离线态，不拖垮主体 |
| refresh_token 轮换导致写回冲突 | 原子写回（对比文件未变才写），失败不重试超过 1 次 |
| 聚合工具场景进程名不匹配 | 全局快捷键手动覆盖形象 |
| 防病毒软件误报脚本行为 | 自用可加白名单；如发布（目前无此计划）需签名 |
| 素材版权 | 自用不处理；**如未来要开源发布，须逐张核查立绘授权** |
---
## 8. 参考资料（思路参考，勿直接复制代码）
- Kimi-Quota-Pet：https://github.com/Downupanddownup/Kimi-Quota-Pet （Kimi OAuth 取数、扣费演出、PowerShell + C# 悬浮窗实现范式）
- dsh-gpt-niang：https://github.com/Deepsleep-one/dsh-gpt-niang （GPT/Codex 额度读取思路）
- DeepSeek 开放平台余额接口：https://api.deepseek.com/user/balance （官方文档为准）
