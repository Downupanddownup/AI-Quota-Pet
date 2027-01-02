using System;
using System.Collections.Generic;
using System.Globalization;
using AiQuotaPet.Agents.DeepSeek.Data;
using AiQuotaPet.Agents.DeepSeek.Policy;
using AiQuotaPet.Agents.DeepSeek.View;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Agents.DeepSeek
{
    public sealed class DeepSeekModule : IAgentModule, ISkinModule, IAgentUiTextProvider, IQuotaPreviewProvider
    {
        // The delivered 1789x1318 sprites all have seven fully transparent rows below the
        // last visible pixel (alpha bbox bottom is y=1311). Docking must anchor that visible
        // edge, otherwise the transparent padding adds an extra gap above the taskbar.
        internal const float DefaultVisibleBodyBottomY = 1311f;

        private readonly double _lowBalanceCny;
        private readonly decimal _lowBalanceDec;
        private readonly string _dataDir;

        public DeepSeekModule(double lowBalanceCny = 20.0, string dataDir = null)
        {
            if (double.IsNaN(lowBalanceCny) || double.IsInfinity(lowBalanceCny) || lowBalanceCny <= 0 || lowBalanceCny > 1000000.0)
                lowBalanceCny = 20.0;
            _lowBalanceCny = lowBalanceCny;
            _lowBalanceDec = (decimal)lowBalanceCny;
            _dataDir = DeepSeekPaths.ResolveDataDir(dataDir);
        }

        public AgentDescriptor Describe()
        {
            return new AgentDescriptor
            {
                Id = DeepSeekProtocol.AgentId,
                DisplayName = "DeepSeek 鲸鱼娘",
                DefaultSkin = "default",
                ProcessNames = new List<string> { "DeepSeek Harness.exe" },
                DefaultSizePx = 454,
                IconAsset = "",
                RequiredMetricKeys = new List<string> { DeepSeekProtocol.MetricBalance },
                Metrics = new List<MetricDefinition>
                {
                    new MetricDefinition { Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", PeriodMinutes = null, ValueKind = "balance", SortOrder = 1 },
                    new MetricDefinition { Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", PeriodMinutes = null, ValueKind = "recorded", SortOrder = 2 }
                }
            };
        }

        public IQuotaProvider CreateProvider() { return new DeepSeekQuotaProvider(_dataDir); }

        public IQuotaPolicy CreatePolicy()
        {
            return new DeepSeekQuotaPolicy(_lowBalanceDec, new DeepSeekLedger(DeepSeekPaths.LedgerFile(_dataDir)));
        }

        public ICharacterView CreateView(IAssetSource assets) { return new DeepSeekCharacterView(assets); }

        public IList<string> GetSupportedRenderers() { return new List<string> { "deepseek-balance", "deepseek-aurora" }; }

        public string ResolveRenderer(string requestedRenderer)
        {
            if (string.IsNullOrEmpty(requestedRenderer)) return "deepseek-balance";
            if (string.Equals(requestedRenderer, "deepseek-balance", StringComparison.Ordinal)) return "deepseek-balance";
            if (string.Equals(requestedRenderer, "deepseek-aurora", StringComparison.Ordinal)) return "deepseek-aurora";
            return null;
        }

        public void ApplySkinDefaults(SkinDescriptor skin, CharacterLayout layout, SkinManifest manifest)
        {
            string display = manifest != null ? manifest.DisplayName : null;
            if (string.IsNullOrEmpty(display)) display = skin.SkinId == "default" ? "DeepSeek 鲸鱼娘" : skin.SkinId;
            skin.DisplayName = display;
            skin.CanvasWidth = layout.CanvasWidth;
            skin.CanvasHeight = layout.CanvasHeight;
            float pivot = layout.PivotX > 0 ? layout.PivotX : layout.CanvasWidth / 2f;
            skin.BodyCenterX = manifest != null && manifest.BodyCenterX.HasValue ? manifest.BodyCenterX.Value : pivot;
            skin.BodyTopY = manifest != null && manifest.BodyTopY.HasValue ? manifest.BodyTopY.Value : 0f;
            skin.BodyBottomY = manifest != null && manifest.BodyBottomY.HasValue ? manifest.BodyBottomY.Value : DefaultVisibleBodyBottomY;
            skin.UseBodyHeightScale = manifest != null && manifest.BodyTopY.HasValue && manifest.BodyBottomY.HasValue;
            ActionSpec spec;
            skin.ActionMarginX = layout.Actions != null && layout.Actions.TryGetValue("consume", out spec) && spec != null ? Math.Abs(spec.OffsetX) : 0f;
        }

        public ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin)
        {
            if (skin == null) return new DeepSeekCharacterView(assets);
            return new DeepSeekCharacterView(assets, skin.AssetDir, skin.Renderer);
        }

        public string BuildSummary(CharacterFrame frame)
        {
            return DeepSeekUiText.BuildSummary(frame, _lowBalanceDec);
        }

        public string BuildHoverText(CharacterFrame frame)
        {
            return DeepSeekUiText.BuildHoverText(frame, _lowBalanceDec);
        }

        public IList<PreviewMenuItem> GetPreviewItems()
        {
            return new List<PreviewMenuItem>
            {
                new PreviewMenuItem { Label = "预览：常态（余额 ¥82.94 / 今日已记 ¥1.20）", ScenarioId = "normal" },
                new PreviewMenuItem { Label = "预览：低余额（¥12.34）", ScenarioId = "low" },
                new PreviewMenuItem { Label = "预览：耗尽（¥0.00）", ScenarioId = "exhausted" },
                new PreviewMenuItem { Label = "预览：离线", ScenarioId = "offline" },
                new PreviewMenuItem { Label = "预览：入场定格", ScenarioId = "enter_freeze" },
                new PreviewMenuItem { Label = "播放一次：入场", ScenarioId = "enter_play" },
                new PreviewMenuItem { Label = "预览：消耗定格（数字先更新）", ScenarioId = "consume_freeze", SeparatorBefore = true },
                new PreviewMenuItem { Label = "播放一次：消耗", ScenarioId = "consume_play" }
            };
        }

        public QuotaPreviewScenario CreatePreview(string scenarioId)
        {
            switch (scenarioId)
            {
                case "normal": return MakePreview("82.94", "1.20", SustainedState.Normal, ShortActionKind.None, false, 0f, "");
                case "low": return MakePreview("12.34", "0.80", SustainedState.Low, ShortActionKind.None, false, 0f, "");
                case "exhausted": return MakePreview("0.00", "23.45", SustainedState.Exhausted, ShortActionKind.None, false, 0f, "");
                case "offline": return MakeOfflinePreview();
                case "enter_freeze": return MakePreview("82.94", "1.20", SustainedState.Normal, ShortActionKind.Enter, true, 0.55f, "");
                case "enter_play": return MakePreview("82.94", "1.20", SustainedState.Normal, ShortActionKind.Enter, false, 0f, "");
                case "consume_freeze": return MakePreview("80.00", "3.20", SustainedState.Normal, ShortActionKind.Consume, true, 0.35f, "余额 -¥0.50");
                case "consume_play": return MakePreview("80.00", "3.20", SustainedState.Normal, ShortActionKind.Consume, false, 0f, "余额 -¥0.50");
                default: return null;
            }
        }

        private static QuotaPreviewScenario MakePreview(string balanceRaw, string todayRaw, SustainedState state,
            ShortActionKind action, bool freeze, float progress, string delta)
        {
            DateTime now = DateTime.UtcNow;
            decimal balance = decimal.Parse(balanceRaw, CultureInfo.InvariantCulture);
            decimal today = decimal.Parse(todayRaw, CultureInfo.InvariantCulture);
            var snap = new QuotaSnapshot
            {
                AgentId = DeepSeekProtocol.AgentId,
                ScopeKey = DeepSeekProtocol.PreviewScope,
                ModeKey = DeepSeekProtocol.PreviewScope,
                ObservedAtUtc = now,
                Status = SnapshotStatus.Ok
            };
            snap.Metrics.Add(new MetricValue
            {
                Key = DeepSeekProtocol.MetricBalance, Label = "余额", Unit = "¥", Value = (double)balance,
                RawValue = balanceRaw, ValueKind = "balance", Status = MetricStatus.Ok
            });
            snap.Metrics.Add(new MetricValue
            {
                Key = DeepSeekProtocol.MetricTodayRecorded, Label = "今日已记", Unit = "¥", Value = (double)today,
                RawValue = todayRaw, ValueKind = "recorded", Status = MetricStatus.Ok
            });
            snap.RawMetrics[DeepSeekProtocol.MetricBalance] = balanceRaw;
            snap.RawMetrics[DeepSeekProtocol.MetricTodayRecorded] = todayRaw;
            DateTime localMidnight = now.ToLocalTime().Date;
            snap.Info[DeepSeekProtocol.InfoWalletFingerprint] = "preview";
            snap.Info[DeepSeekProtocol.InfoLastSuccessAtUtc] = now.ToString("o", CultureInfo.InvariantCulture);
            snap.Info[DeepSeekProtocol.InfoDayStartedAtUtc] = localMidnight.ToUniversalTime().ToString("o", CultureInfo.InvariantCulture);
            snap.Info[DeepSeekProtocol.InfoLocalDate] = now.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            snap.Info[DeepSeekProtocol.InfoTestPreview] = "1";
            return new QuotaPreviewScenario
            {
                Snapshot = snap,
                State = state,
                Action = action,
                Freeze = freeze,
                FreezeProgress = progress,
                DeltaText = delta ?? ""
            };
        }

        private static QuotaPreviewScenario MakeOfflinePreview()
        {
            DateTime now = DateTime.UtcNow;
            var snap = new QuotaSnapshot
            {
                AgentId = DeepSeekProtocol.AgentId,
                ScopeKey = DeepSeekProtocol.PreviewScope,
                ModeKey = DeepSeekProtocol.PreviewScope,
                ObservedAtUtc = now,
                Status = SnapshotStatus.Unavailable,
                ErrorCode = "preview_offline"
            };
            snap.Info[DeepSeekProtocol.InfoTestPreview] = "1";
            return new QuotaPreviewScenario { Snapshot = snap, State = SustainedState.Offline };
        }
    }
}
