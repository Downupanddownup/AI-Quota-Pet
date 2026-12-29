# 原 Kimi 桌宠 → 新项目函数/模块迁移映射表

原项目（只读参考，未修改）：`C:\NotSystem\project\Kimi-Quota-Pet\kimi_pet.ps1`（内嵌 C# 行号基于盘点时版本）。
新项目运行不依赖原仓库、`need/` 目录或临时探针。

| 原位置（行号） | 原函数 / 字段 | 新位置 | 迁移方式与刻意调整 |
| --- | --- | --- | --- |
| 1024 常量区（1141–1149） | `SpriteSourceW = 1024`、`PanelQuadX = {376.68,704.25,726.08,395.69}`、`PanelQuadY = {669.34,632.48,833.27,870.13}` | `assets/kimi/default/layout.json` → `Quads.panel` | 精确保留 1024² 源图坐标并统一加 `OX=140` 放入 `1304×1024` 逻辑画布（圆环外沿不再越出小窗边界）。磁盘上的 `panel_quad.txt` 是旧 1720² 流程残留、原代码从不读取，**已忽略不采用**。 |
| 1197–1198、142–450 | `BadgeCx=13`、`BadgeCy=138`、`RingBadge`（4x 超采样、白色内盘、已用弧、时间刻度、`PctText`/`Countdown5h`） | `src/Agents/Kimi/View/KimiRingBadge.cs` + `KimiCharacterView.DrawRing` | 原公式与配色原样迁移；圆环位图本身绝不翻转，只平移圆心 `x`；当 5h 百分比缺失但有重置时间时按原逻辑显示倒计时，时间刻度保留。 |
| 2555–2580、1230–1233 | `LoadExpressionArt`、四表情索引 `11/22/12/21` 与回退 `sprite.png` | `assets/kimi/default/images/`、`layout.json Images` | 原样复制四张独立 PNG 与 `sprite.png`；五组表现映射：`normal→11`、`low→12`、`offline→21`、`enter→11`（加上浮位移）、`consume→22`（闭眼汗滴），关闭/缺图时按 `FallbackImage` 回退。 |
| 2585–2609、2624–2648 | `EnsureMoodCache`、`SetExpression` | `KimiCharacterView._scaledCache` / `GetScaledImage` | 按 `路径+窗口像素尺寸+镜像` 缓存缩放后位图，换表情不重算全窗布局；缓存上限 8 张，隐藏释放重资源接口 `ReleaseHeavyResources()`。 |
| 1149 附近 / 6019 注释 / 7128 | `limit_month_total` 口径、`booster_wallet.balance.amountLeft` | `src/Agents/Kimi/Data/KimiUsagesParser.cs` | `ParseUsages`、`ParseUsagesPlan` 静态纯函数原样移植。主面板坚持取 `limit_month_total`（不用 `limit_month_code`）；`booster_wallet:null` 安全得 0；`amountLeft` 按原 `CentsFromMicro` 规则换算；5h 解析层剩余比例只在边界处转换一次为“已用”。 |
| 7008–7100、6974、6988–7000 | `ParseIsoToUnix`、`JsonObjectAt`、`JsonObjectValue`、`JsonNumberAfter`、`JsonStringAfter`、`JsonEsc` | `src/Agents/Kimi/Data/KimiJson.cs` | 纯函数静态移植，不依赖第三方 JSON 库；时间解析统一 UTC，Unix 时间戳用 epoch 加减计算，兼容 .NET 4.x。 |
| 7165–7195 | `ParseKimiValue`（桌面 `GetSubscriptionStats`） | `KimiUsagesParser.ParseDesktopStats` + `BuildDesktopSnapshot` | 保留 `amountUsedRatio`、`moneyLeft/priceInCents`、5h/7d 与月重置时间；**去掉**原代码把 `Trunc(body)` 放进错误的写法，失败只返回脱敏错误码。5h 百分比从 Kimi Code `/usages` 缓存补齐，过期则退回倒计时/`--`。 |
| 6494–6502、6659–6764 | `ReadShared`（`FileShare.ReadWrite \| FileShare.Delete`）、leveldb `FindLsValues`/`HarvestTokens`/`WideToNarrow`/`FirstJwt`/`JwtExp`/`JwtTyp` | `KimiAuthManager.ReadDesktopTokenAsync` / `ScanLeveldb` 等 | 原样保留 WAL 与 SSTable 两种读取、Latin1 编码 `28591`、排除 `typ=refresh`、按文件修改时间新→旧首个有效 access_token 胜出、内存 `_selfToken` 自续期且**绝不写回 leveldb**。 |
| 6831–6890、6895–6969 | `OAuthRefreshHttp`、`PersistKimiCodeCreds`、`ReadKimiCodeOAuthToken` | `KimiAuthManager.ReadKimiCodeOAuthTokenAsync` / `PersistKimiCodeCreds` | 保留 60s 余量快路径、45s 失败冷却、400/401 等 400ms 后重读磁盘收养新 `refresh_token`、二次核对 `refresh_token` 未变后 `File.Replace` 原子写回（UTF-8 无 BOM）与异常时采用磁盘新票。改为 `async/await` + `SemaphoreSlim` 避免跨 `lock` await，支持真实取消；不记录令牌与原始响应。 |
| 6811–6819、6766–6776、6467–6479 | `FetchUsages`、`FetchKimi`、接口 URL 环境变量 | `KimiAuthManager.FetchUsagesAsync` / `FetchDesktopStatsAsync` | 用 `HttpClient.SendAsync(req, ct)` 真实响应取消（原同步 `GetResult` 不可取消）；TLS 1.2、15s 超时、系统默认代理；401 时 OAuth 强刷一次重试；缺 `limit_month_total` 直接回退不盲目刷票。 |
| 6049–6080 | `UpdateRingData` | `KimiQuotaProvider.EnsureRingCacheAsync` | 桌面端兜底时补 5h 圆环；**刻意修正**原代码 `ReadKimiCodeOAuthToken(true)` 每次强制换票的坑，改用 `false` 优先用未过期文件票；60s 节流。 |
| 7290–7309、7380–7465 | `FetchReadingSync` / `PollNow`（10s 定时轮询） | `src/Agents/Kimi/Data/KimiQuotaProvider.cs` + `src/Core/PetCore.cs` | 交还 Core 统一调度：仅当前显示角色查询、切入即刷、默认 30s 周期、单飞合并、取消与激活序号隔离；隐藏角色 `SuspendAsync` 取消在途读取。账号隔离用 JWT `sub` 的内存哈希指纹作 `ScopeKey`（随换票不变、换账号变，且不落盘不日志）。 |
| 5637–5891、5412–5481 | `BuildPlanPairPanel`、`MeasurePlanPair`、`BuildSinglePanel`、`LabelSizeFor`、`DigitSizeFor`、`DrawPlanBar` | `src/Agents/Kimi/View/KimiPanelRenderer.cs` | 原公式逐行移植：已用/剩余合计恒为 `100.00`、`GenericTypographic` 防末位裁切、橙条为已用、象牙刻度为时间流逝比例。新增耗尽红色“已用尽/5小时已用尽”徽标（不遮数字）与角色标准的五组映射。 |
| 4620–4702、4548–4554 | `UpdateLayeredWindow`、DIB 预乘 alpha、`WS_EX_LAYERED` / `TOOLWINDOW` / `NOACTIVATE` | `src/Windows/LayeredWindowRenderer.cs`、`src/Windows/PetWindow.cs` | 从原“全虚拟屏 20MB 大画布”简化为每宠物一个小分层窗口；DIB 每次整帧推送（避免局部 DIB 鬼影），像素转预乘 BGRA。像素 alpha 命中图实现透明区域点击穿透，处理 `WM_MOUSEACTIVATE=MA_NOACTIVATE` 保证拖动/右键不抢前台。 |
| 1725–1841、2025–2156、4388–4412 | 右键菜单、托盘、停靠角与自由位置 | `src/App/PetApplicationContext.cs`、`src/Windows/PetWindow.cs`、`src/Storage/SettingsStore.cs` | 统一改由 Core 状态机驱动；尺寸/左右停靠/不吸附/自由坐标/翻转全部存入 `%LOCALAPPDATA%\AI-Quota-Pet\settings.json`，所有重排路径走同一个 `ApplyDesktopLayout`。 |

## 刻意不带入新工程的原功能

按用户与各轮确认范围，以下功能**不移植**：音效与 MCI `SoundPool`、音量菜单、按固定 `0.01` 步长拆分扣费与多段飘字队列、饭碗/额外钱包彩蛋堆叠、夜间定时换脸（表情改由五组状态驱动）、`panel_quad.txt` 旧坐标覆盖、脚本内嵌编译和 ASCII `\uXXXX` 转义写法（新工程为独立 UTF-8 `.cs` 源文件预编译 EXE）。
