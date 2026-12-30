# AI Quota Pet（多 AI 娘额度桌宠）

Windows 个人自用、绿色免安装的多 AI 娘桌宠。**一个透明置顶悬浮窗，任一时刻只显示一位角色和对应额度，全程无声。**

本版本内置两个真实角色：

- **Kimi 娘**（`Kimi Code.exe` 前台时自动出现）：保留原有立绘四表情、平板透视双栏（已用/剩余）、5 小时已用圆环、时间刻度、额外钱包兼容显示。
- **Codex 龙娘**（`ChatGPT.exe` 前台时自动出现）：读取官方 Codex App Server `account/rateLimits/read`。默认立绘为白龙娘手持黑板正式形象：板面左栏显示长周期已用（如周已用）、右栏显示剩余（如周剩余），底行显示告警/耗尽/缺值/旧值等状态或进度条，头侧圆环显示短周期已用（如 5h 已用）；常态、见底/耗尽、离线、入场、消耗五种表现随状态切换。

## 0. 仓库里有什么（目录一览）

| 目录 / 文件 | 作用 | 是否在 Git 仓库中 |
| --- | --- | --- |
| `src/` | 正式 C# 源码（Contracts、Core、Rules、Windows、Presentation、Storage、Agents、App） | 是 |
| `assets/` | 角色立绘、布局 `layout.json`、托盘图标与许可说明（编译和运行必需） | 是 |
| `tests/` | 离线自动测试源码（`build.ps1` 默认会编译运行） | 是 |
| `tools/` | 独立验证工具源码（Codex 取数探针、窗口识别探针、截图工具、内存与桌面实拍验收） | 是（只含源码，不含编译出的 EXE） |
| `docs/` | 工程映射表、给 GPT 的龙娘美术交接说明与实机/对照截图 | 是 |
| `need/` | 原始需求、历轮讨论文档（`v1.md`…）与基础参考资料（参考图、字幕评论等） | 是（**排除 `.aiprocess*` 私有目录、`素材草稿/`、`CodeReview_*` 目录**） |
| `build.ps1` | 一键编译 + 复制素材 + 跑离线测试脚本 | 是 |
| `build-and-run.cmd` | **双击即自动编译（跳过测试加快速度）并启动桌宠**的便捷脚本 | 是 |
| `out/` | 本地编译输出目录（`out/release/` 运行包、`out/work/` 测试与探针） | **否**（被 `/out/` 忽略，每台电脑自己编译生成） |
| `.aiprocess*`（任何层级下以 `.aiprocess` 开头的目录/文件） | 本机 AI Process 流程工具的私有统计、配对日志与状态目录（如 `need/.aiprocess-repo`、`need/多AI娘桌宠/.aiprocess`） | **否**（被 `.gitignore` 通用规则 `.aiprocess*` 统一排除） |

> **为什么仓库里看不到 `AI-Quota-Pet.exe`？**
> 本仓库采用纯源码管理：编译好的 EXE 和 `out/release/` 运行包不入库。原因是源码仓库保持干净、跨机器同步时不携带二进制冲突；在本机或笔记本上用 Windows 自带的 .NET Framework 编译器编译只需几秒，不需要安装 Visual Studio 或任何 SDK。

## 1. 快速开始

### 方式 A：从源码在本机或笔记本一键编译并运行（最推荐，笔记本几秒搞定）

要求：**Windows 10 / 11**，系统自带 .NET Framework 4.x 与 PowerShell 5.1 即可。**无需安装 Visual Studio、无需安装 `dotnet` SDK、无需下载 NuGet 包**（`build.ps1` 直接调用系统 `C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`，若不存在自动回退 32 位路径）。

1. 把仓库拉到电脑（二选一）：
   - 命令行：`git clone https://github.com/Downupanddownup/AI-Quota-Pet.git`
   - 网页下载：在 GitHub 仓库页面点 `Code → Download ZIP`，下载后完整解压。
2. **双击仓库根目录的 `build-and-run.cmd`**：
   - 它会在后台调用 `build.ps1 -SkipTests`（跳过离线单元测试以加快速度，约几秒编完），随后自动启动编译出的 `out\release\AI-Quota-Pet.exe`。
   - 若以后 `git pull` 拉到了新代码或自己改了代码，再双击一次它即可：它会重新编译并重启桌宠（正在运行的同名实例会先被关闭以解除 EXE 文件锁）。
3. 以后日常使用：直接双击生成的 `out\release\AI-Quota-Pet.exe` 即可（这个 EXE 自包含运行，前提是同目录下的 `assets\` 文件夹跟着它在一起，不要单独把 EXE 拷走而不带 `assets`）。

**笔记本读取额度的前提**：笔记本上仍需在系统里分别登录 **Kimi Code** 和 **ChatGPT / Codex 桌面端**。程序复用各客户端已有的登录状态取数，不读取导出凭据文件；Codex 取数会在龙娘显示期间拉起一个 App Server 子进程，切走时自动关闭。

### 方式 B：手动用 PowerShell 编译（含完整离线单元测试）

```powershell
# 1. 编译并运行全部离线单元测试（约 10 秒）
powershell -NoProfile -ExecutionPolicy Bypass -File "build.ps1"

# 2. 启动桌宠（重要：build.ps1 编完不会自动启动，要再执行这一行）
Start-Process ".\out\release\AI-Quota-Pet.exe"
```

- `build.ps1` 在重编译前会先关闭占用目标 EXE 的正在运行的实例（否则 Windows 会锁文件导致编译失败），编完跑完测试后**只生成包、不自动拉起桌宠**，所以上面第 2 行不能省。
- 全量清理重建：`powershell -NoProfile -ExecutionPolicy Bypass -File build.ps1 -Clean`
- 构建后产物位置：
  - `out/release/`：唯一交付运行包（只含 `AI-Quota-Pet.exe`、`README.md` 和 `assets/`，不含测试程序或探针）。
  - `out/work/`：测试程序与独立验证探针（不要日常双击这里的工具 EXE）。

### 方式 C：拿到别人已经编译好的运行目录直接运行

如果你手里有一份别人编译好的 `out/release/` 文件夹（或打包好的 `AI-Quota-Pet-release.zip`）：

1. 把**整个文件夹**完整解压/复制到本机（必须包含 `AI-Quota-Pet.exe` 和旁边的 `assets/` 目录）。
2. 确保系统装有 .NET Framework 4.x（Win10/11 自带），双击 `AI-Quota-Pet.exe` 即可运行。
3. 笔记本不需要装任何编译环境。

### 重复启动、位置找不到与退出

- **已经在运行时**：看桌面右下角立绘或系统托盘图标。程序有单实例保护，重复双击不会开出第二只（第二次启动会直接退出）。
- **找不到窗口在哪**：右键托盘图标（或在立绘上右键）→ `位置与吸附` → 选 `右下角停靠` 或 `左下角停靠` 让它归位；确认启用的角色不是全部关闭状态（菜单 `启用 / 关闭角色` 里可勾选启用）。
- **退出**：右键立绘或托盘图标 → **退出**。这会干净关闭桌宠自己拉起的 Codex App Server 子进程并收起托盘图标。退出后想再开，重新双击 `AI-Quota-Pet.exe`。

### 设置与日志存放位置（不写进仓库，也不进运行包）

- 配置：`%LOCALAPPDATA%\AI-Quota-Pet\settings.json`（尺寸、左右停靠、自由坐标、启停开关、翻转设置）
- 脱敏运行日志：`%LOCALAPPDATA%\AI-Quota-Pet\logs\`（只记切换角色和脱敏状态码，不记令牌、窗口标题或原始接口响应体）

两台电脑各自的桌面坐标、窗口配置和日志存在各自的用户目录里，不会通过 Git 仓库互相覆盖。

## 2. 右键菜单与托盘说明

左键按住角色实心区域可拖动；透明区域点击穿透，不会挡住后面的应用，也不会抢走前台窗口焦点（桌宠窗口本身带 `WS_EX_NOACTIVATE`）。

右键立绘（或右键托盘图标）菜单：

- **立即刷新**：马上重新查询当前角色额度；若正处于预览测试，会先退出预览恢复真实数据。
- **切换角色**：手动选择 Kimi 娘或 Codex 龙娘（不激活外部应用窗口；菜单关闭后的焦点恢复不会撤销手选）。
- **启用 / 关闭角色**：单独停用某家后它不再参与自动匹配、查询或显示；全部关闭时悬浮窗收起，托盘图标保留，可随时重新启用。开关跨重启保存。
- **尺寸**：340 / 454 / 624 像素三档。
- **位置与吸附**：左下角停靠、右下角停靠、不吸附（自由位置）。自由位置跨重启保留；立绘可翻转但文字与数字始终正向。
- **演出测试**：无需真实扣费即可预览五组表现（常态、见底/耗尽、离线、入场、消耗）和模拟场景。测试画面带黄色“测试”角标，退出测试、立即刷新或切到另一真实角色后自动恢复真实数据。

## 3. 自动跟随规则与本期范围

仅按前台窗口的**进程名精确匹配**（忽略大小写，统一是否带 `.exe`）：

- `Kimi Code.exe` → Kimi 娘
- `ChatGPT.exe` → Codex 龙娘（后台取数的 `codex.exe` 不参与识别）
- AI Process 快捷窗（标题可能是“一窗”“二窗”等）、桌宠自身窗口/菜单、编辑器、浏览器、Win+S 搜索框、普通文档窗口 → **保持当前角色不变**。

监听以 Win32 `EVENT_SYSTEM_FOREGROUND` 钩子为主，并辅以约 250ms 一次的轻量前台句柄核对（不扫全窗口、不读标题、不查额度），防止个别前台切换未送达原始钩子回调时角色卡住。

**本期范围与暂缓项（如实说明）**：

- **F09（AI 规则自动调优全套）**：未实现窗口标题历史库、正则回放、自动调优与 CLI 工具；仅保留独立的进程匹配模块与测试。后续如接入标题细分再按框架标准第 4 节扩展。
- **龙娘正式美术**：Codex 默认已启用白龙娘手持黑板正式立绘与板面贴合/头侧圆环绘制，素材与坐标在 `assets/codex/default/`。配置损坏或整套资源不可用时自动回退到原 `placeholder.png` 与三张指标卡布局。早期占位阶段给 GPT 的美术交接材料仍保留在 `docs/art-handoff/GPT龙娘美术交接说明.md` 供历史对照。
- **其他平台**：DeepSeek、千问等按接口预留了横向扩展能力，本期未接入真实服务；Windows Terminal 内切换标签的多 Agent 场景不在本期桌面进程匹配范围内。

## 4. 独立验证工具与发布说明

### 独立验证与验收工具（源码在 `tools/` 各子目录，`build.ps1` 编译到 `out/work/tools/`）

- `CodexProbe.exe`：验证动态定位 `codex.exe`、按需与常驻连接复用对比、子进程专用工作集、`SuspendAsync` 退出子进程、慢暂停不误杀新连接竞态、取消不判离线。
- `WindowProbe.exe`：用正式 `Rules` 匹配代码和持续消息循环钩子做窗口识别测试（快捷窗两条路径、真实 Win+S 搜索输入 ChatGPT 回车、双关键词标题反例），并用独立 15ms 前台采样对照原始钩子事件。**运行会短暂切换你的前台窗口并在结束时恢复。**
- `ShotRunner.exe --live --out <目录> --assets out/release/assets`：生成真实额度截图 + 五组预览 + 多尺寸左右停靠对照图和深浅背景拼图。
- `MemoryRunner.exe`：实测分层窗口下角色驻留与高频切换后的内存回落、GDI/USER 句柄稳定性、隐藏角色子进程释放；并复制 `out/release` 到临时目录验证单实例、预置设置加载、WM_CLOSE 退出无子进程残留、运行目录零配置/日志写入。
- `Invoke-LiveDesktopAcceptance.ps1`（内部调用 `DesktopProof.exe`）：重启正式桌宠，真实切换 ChatGPT/Kimi Code 验证角色跟随与隐藏子进程关闭，并输出桌面实拍图。**注意：运行该脚本会退出正在运行的旧版 Kimi 桌宠进程并只保留新桌宠运行（不会删除或修改原仓库文件）。**
- `Fix01Verifier.exe`：结果微调 01 的综合验收工具（验证离线 ShotRunner 双顺序与换图隔离、5 张小样多轮内存/GDI 趋势，以及隔离实例上的非置顶遮挡覆盖与物理鼠标拖动丝滑吸附；使用独立实例键和临时设置目录，不修改用户显示偏好）。

### 关于把发布版 EXE 放到 GitHub（可选做法）

本仓库源码中**不直接提交编译出来的 EXE 或 `out/`**。如果你以后想发布一个免编译的下载版给别人，推荐用 GitHub 自带的 **Releases** 功能：

1. 本机运行 `build.ps1` 确认测试通过。
2. 打包运行目录为 zip（输出到桌面，避免留在仓库里）：
   ```powershell
   Compress-Archive -Path "out\release\*" -DestinationPath "$env:USERPROFILE\Desktop\AI-Quota-Pet-release.zip" -Force
   ```
3. 打开仓库网页 `Releases` → `Draft a new release` → 新建标签（如 `v0.1-preview`）→ 上传桌面的 `AI-Quota-Pet-release.zip` → 发布。

Release 附件是网页上传的独立文件，不受 `.gitignore` 影响，也不会让源码 Git 历史膨胀。提醒下载者：**压缩包要完整解压，`AI-Quota-Pet.exe` 必须和旁边的 `assets/` 一起用。**

## 5. 许可与素材说明（公开仓库请阅读）

- **代码许可**：本仓库代码遵循 MIT 许可，完整文本与版权行见根目录 `LICENSE`（保留 `VKmich16` 与 `Kimi-Quota-Pet contributors` 原始署名）。从 `Kimi-Quota-Pet` 移植的数据解析、OAuth 保护、平板与圆环绘制及外壳 lineage 均已在 `assets/kimi/LICENSE.txt` 中保留原始 MIT 文本。
- **Kimi 立绘与图标不适用代码 MIT 许可**：`assets/kimi/default/images/` 下的立绘与 `pet.ico` 来自 Kimi-Quota-Pet 原项目自备素材（详见 `assets/kimi/素材与许可说明.txt`）。原仓库注明：“为本项目自备素材，由项目作者用图像生成模型创作，不适用上面的代码许可，转载/二次使用请自行确认。”本仓库公开可见**不代表**第三方立绘被开源授权。
- **参考资料图片版权**：`need/基础信息/参考图/` 内的角色截图来自公开视频（B 站社区考据资料），**版权归原作者与 UP 主所有**，仅作为角色性格考据参考保留，请勿用于商业用途或单独二次分发。程序编译出的运行包（`out/release/`）中**不包含**这些参考截图。
- **Codex 龙娘立绘素材**：`assets/codex/default/images/` 下的 `normal.png`、`consume.png`、`low.png`、`offline.png`、`fallback.png` 为本项目使用图像生成模型生成并经程序差分合成、去底处理的龙娘正式立绘，原图右下角“豆包 AI 生成”水印按自用约定保留；仅供本桌宠项目使用，不随代码 MIT 许可自动授权二次分发。`placeholder.png` 为本项目代码绘制的临时占位图形，保留作为回退用途。
