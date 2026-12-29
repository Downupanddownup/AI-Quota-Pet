# 给 GPT 的 Codex 龙娘正式美术交接说明

> 交接时点：首期双角色程序联调已通过并已在真实桌面运行（Kimi 娘保留原形象 + Codex 龙娘接真实额度、用代码绘制的占位立绘运行）。
> 本文件面向接手设计龙娘正式形象的 GPT（ChatGPT）撰写。目标是：**先画 1 张常态基准图，经用户确认后，再以它为底改出 4 张差分；换图时尽量只改资源与布局文件，不重写取数或调度。**

## 1. 你需要先看的素材文件（全部在本地，无需上传账号资料）

项目根目录：`C:\NotSystem\project\AI-Quota-Pet`。以下路径均相对项目根目录：

| 文件 | 内容用途 |
| --- | --- |
| `docs/art-handoff/codex_layout_safezones.png` | **画布与读数安全区示意图**：标出了当前占位布局下人物主体安全区、读数卡矩形、程序绘制横幅位置及像素坐标 |
| `docs/art-handoff/screenshots/desktop_live_codex_real.png` | **桌面实拍**：当前 454px 龙娘占位程序在真实桌面上的显示（真实 Codex 额度：周已用/周剩余/5 小时已用） |
| `docs/art-handoff/screenshots/desktop_live_kimi_real.png` | **桌面实拍**：同一桌面上现有 Kimi 娘的立绘、平板和圆环效果（画风精致度与排版参考基准） |
| `docs/art-handoff/screenshots/codex_sheet_5groups_dark_454.png` | 龙娘五组表现（常态、见底、耗尽、离线、入场定格、消耗定格）在深色桌面背景下的对照 |
| `docs/art-handoff/screenshots/codex_sheet_5groups_light_454.png` | 同一组画面在浅色桌面背景下的对照（检查透明边缘与文字对比度） |
| `docs/art-handoff/screenshots/codex_sheet_sizes_docks.png` | 340 / 454 / 624 三档尺寸 × 左下 / 右下停靠，使用用户指定的检验场景“周剩余 57% / 5 小时已用 98%” |
| `docs/art-handoff/screenshots/kimi_sheet_5groups_dark_454.png` | Kimi 娘用既有四张表情映射五组的实际效果（低配额=12、离线=21、消耗=22） |
| `docs/art-handoff/screenshots/codex/` 与 `kimi/` 子目录 | 每张单独 PNG（含 `size_340_dock_left.png`、`size_454_dock_right.png`、`preview_stress_57_98_454_right.png`、`preview_partial_missing_454_right.png` 等） |
| `assets/codex/default/layout.json` | 当前龙娘布局文件（本交接说明发布后以最新文件内容为准） |

龙娘早期人设与参考背景（位于 `need/基础信息/`，**只作设计参考，不要把截图直接打进运行包**）：
- `参考图/龙娘/` 六张高清截图：优先参考《龙娘半身全脸》和《龙年蹲立侧身》。只有侧身/回眸素材，没有全身正面图。
- 已定角色方向：白发、成对浅色龙角、尖耳、淡紫灰眼睛、微侧身回眸；**平时沉稳耐看，入场时下巴略抬稍显骄傲，额度紧张时和你站在一边**（眉心微收、尾尖卷紧，目光指向紧张的那项指标）。“贪婪”社区梗在本项目转化为“珍惜自己的储藏”，**不做扣分/扣款语义**。
- 避开与 Kimi 的同质化：Kimi 已经是正面捧黑色平板 + 白发深蓝女仆装；龙娘需要有自身轮廓与姿态辨识度（例如微侧身托晶板或身侧读数），双角与眼神要清晰，缩到 340px 仍能一眼区分。

## 2. 当前程序布局是怎么工作的（换图改哪里）

### 2.1 文件与目录

龙娘资源目录：`assets/codex/default/`
- 布局文件：`assets/codex/default/layout.json`
- 图片目录：`assets/codex/default/images/`

程序运行时从 **EXE 所在目录的 `assets/`** 解析相对路径。构建脚本 `build.ps1` 会把整个 `assets/` 原样复制到 `out/release/assets/`。**构建脚本不会覆盖已存在的图片**（除非手动对独立的占位生成器传 `--force`，正常构建不会传），所以你放进 `assets/` 的正式图不会在编译时丢失。

### 2.2 图片键名映射（`layout.json` 的 `Images`）

当前五组表现读以下键（所有路径相对于 `assets/codex/default/`）：

| `Images` 键 | 对应场景 | 持续还是短动作 | 建议文件名 |
| --- | --- | --- | --- |
| `normal` | 常态（读数有效无需提醒） | 持续停留 | `images/codex_normal.png` |
| `low` | 见底（某项 ≤ 提醒阈值）与耗尽共用人物图 | 持续停留 | `images/codex_low.png` |
| `offline` | 离线/不可用（缺值显示 `--`，保留有效项） | 持续停留 | `images/codex_offline.png` |
| `enter` | 入场短动作代表图（播放时短促上浮，结束回当前持续状态） | 短动作（默认约 680ms） | `images/codex_enter.png` |
| `consume` | 消耗短动作代表图（数字立即更新，短动作结束后回到最新持续状态） | 短动作（默认约 860ms） | `images/codex_consume.png` |

注意：**见底与耗尽当前共用 `low` 图**，程序通过横幅文案（`见底提醒…` vs `已耗尽提醒 · 请查看标红指标`）和卡片红框区分（见 `codex_sheet_5groups_dark_454.png` 前两排右列）。这符合《AI 娘角色设计标准》第 2 节“可共用人物图，但需明确区分”。如果你认为龙娘耗尽值得单独表情，也可以额外交一张耗尽参考稿，程序侧再在 `Agents/Codex/View/` 增加映射即可。

**画布要求**：五张图片建议统一相同像素尺寸（PNG 透明背景，alpha 通道干净），例如 `1200×1100` 或与 `layout.json` 的 `CanvasWidth/CanvasHeight` 一致。差分图要与常态做身体、五官、道具基准对齐（静态目标像素级对齐，非有意动作位移不得有跳位）。

### 2.3 逻辑画布坐标与读数锚点

- 当前逻辑画布：`CanvasWidth = 1200`、`CanvasHeight = 1100`，原点为左上角 `(0,0)`，坐标单位是原始画布像素；运行时程序统一按窗口大小缩放，所以**图片上不要画任何示例数字、百分号或文字标签**，数字由程序实时独立绘制。
- 当前读数卡（在 `layout.json` 的 `Regions` 中）：
  - `long_used`（周已用）：`X=70, Y=840, W=320, H=190`
  - `long_remaining`（周剩余）：`X=440, Y=840, W=320, H=190`
  - `short_used`（5小时已用）：`X=810, Y=840, W=320, H=190`
- 状态横幅当前绘制在 `x=70..1130, y=748..810`（逻辑像素）。人物身体、手指、道具、尾尖建议避开下方 `y=740..1045` 区域，以免视觉遮挡或让人误以为手指在报数。
- 如果新构图需要调整读数位置：直接改 `layout.json` 的 `Regions` 矩形即可移动三张卡片（卡片样式和横幅由 `src/Agents/Codex/View/CodexPlaceholderView.cs` 绘制）。
- 如果新构图是“手托斜面晶板”，或横幅需要移动位置/贴合晶板透视：
  - 可修改 `src/Agents/Codex/View/` 下的绘制类（把 `CodexPlaceholderView` 里的卡片背景/横幅颜色、位置参数抽出或换成你自己的 `CodexCharacterView` 并在 `CodexModule.CreateView` 里换返回类型），**不要**改动 `Agents/Codex/Data/`、`src/Core/` 或 `src/Windows/`。
  - 若需要四边形透视绘制，`CharacterLayout` 已支持 `Quads`（四点 TL,TR,BR,BL，参考 `src/Agents/Kimi/View/KimiCharacterView.cs` 中平板 `DrawPanel` 的做法）。
  - `layout.json` 的 `Actions` 可配置 `enter` / `consume` 的 `DurationMs`（以及偏移参数）。
- 关于镜像：右键菜单有“翻转立绘”功能。`CodexPlaceholderView.ResolveMirror` 默认跟随用户翻转开关镜像立绘，读数卡与文字始终正向绘制、不跟随翻转。

## 3. 推荐的出图流程

1. **先看用户反馈与本说明截图**，定唯一构图（例如：身侧晶板托读数 vs 底部独立读数带），必要时把画布尺寸微调为更合适的比例（修改 `layout.json` 的 `CanvasWidth/CanvasHeight` 后窗口宽高比会自动跟随，保持约为宠物立绘比例即可）。
2. 产出 **1 张常态基准图**（`PNG`、透明背景、统一逻辑画布尺寸、不画数字），交给用户确认脸、性格、双角轮廓和读数留白是否满意。
3. 用户确认基准图后，**以这张图编辑改出另外 4 张差分**（不要分别独立重绘五张，否则身体与五官会漂移）：
   - **见底**：眉心微收、视线/手指转向紧张项（例如短周期紧张时眼神或指尖偏向 `short_used` 卡片方向）、尾尖卷紧；整体身体与面板锚点不动。
   - **离线**：眉头与尾尖放松、略偏头像在确认失去的信号，与“耗尽心疼”的神情明显拉开；手部位置保持读数区无遮挡。
   - **入场**：下巴略抬、视线从面板抬向你（带一点自信的骄傲），身体基准与常态对齐以便淡入过渡自然。
   - **消耗**：眼神下移瞥向变化读数、扶住面板的指尖轻收；只动表情与指尖/视线局部，身体不动。
4. 将五张图放进 `assets/codex/default/images/` 并更新 `layout.json` 的 `Images` 与 `Regions`（若改画布尺寸同步改 `CanvasWidth/CanvasHeight`）。
5. 运行构建与截图自检：

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File C:\NotSystem\project\AI-Quota-Pet\build.ps1
# 生成五组/尺寸/深浅背景对照与真实读数截图（不影响正在运行的宠物配置）：
C:\NotSystem\project\AI-Quota-Pet\out\work\tools\ShotRunner.exe --live --out C:\NotSystem\project\AI-Quota-Pet\docs\art-handoff\screenshots --assets C:\NotSystem\project\AI-Quota-Pet\out\release\assets
```

6. 自检重点（对照《AI 娘角色设计标准》第 3 节）：
   - 340px 最小尺寸、左右停靠和自由翻转下，三个数字是否无需悬停就能一眼读懂；“周剩余 57%、5 小时已用 98%”是否一眼看出紧张的是右上角/短周期那一项。
   - 手指/道具是否遮住读数区；立绘镜像翻转后文字与数字是否仍然正向。
   - 见底与离线、耗尽与离线是否能一眼区分；离线 `--` 是否和 `0%` 分得清。
   - 入场/消耗动作与持续状态之间是否身体跳位（可在右键菜单“演出测试”里现场播放观察；若 `AI-Quota-Pet.exe` 正在运行，替换 `out/release/assets/` 中对应文件后重启一次桌宠即可加载新图）。

## 4. 换图后仍需 Kimi/程序侧配合复查的事项

换图不等于自动通过美术验收。正式素材替换后需复查：多尺寸可读性、左右停靠位置、镜像下文字正向、差分跳位、快速切换过渡与动画打断后回到最新持续状态，以及正式美术阶段的 D 阶段终验结论（从“程序联调通过、龙娘正式美术待验”更新为正式美术验收结论）。
