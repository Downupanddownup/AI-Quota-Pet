using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Tests.QwenSim
{
    // Non-percent metric ("times/day") extension check: Core must not assume month/week/currency.
    public sealed class QwenSimModule : IAgentModule
    {
        private readonly Queue<KeyValuePair<double, string>> _script = new Queue<KeyValuePair<double, string>>();
        private readonly object _scriptGate = new object();

        public void Enqueue(double remainingCount, string dayModeKey)
        {
            lock (_scriptGate) _script.Enqueue(new KeyValuePair<double, string>(remainingCount, dayModeKey));
        }

        public AgentDescriptor Describe()
        {
            return new AgentDescriptor
            {
                Id = "qwen-sim",
                DisplayName = "千问模拟娘",
                DefaultSkin = "default",
                ProcessNames = new List<string> { "QwenSim.exe" },
                RequiredMetricKeys = new List<string> { "daily_remaining" },
                Metrics = new List<MetricDefinition>
                {
                    new MetricDefinition { Key = "daily_remaining", Label = "今日剩余次数", Unit = "次", ValueKind = "remaining", SortOrder = 1 }
                }
            };
        }

        public IQuotaProvider CreateProvider() { return new QwenProvider(this); }
        public IQuotaPolicy CreatePolicy() { return new QwenPolicy(); }
        public ICharacterView CreateView(IAssetSource assets) { return new QwenView(); }

        private sealed class QwenProvider : IQuotaProvider
        {
            private readonly QwenSimModule _owner;
            public QwenProvider(QwenSimModule owner) { _owner = owner; }

            public Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
            {
                double value = 100;
                string mode = "day1";
                lock (_owner._scriptGate)
                {
                    if (_owner._script.Count > 0)
                    {
                        var kv = _owner._script.Dequeue();
                        value = kv.Key;
                        mode = kv.Value;
                    }
                }
                var snap = new QuotaSnapshot
                {
                    AgentId = "qwen-sim", ScopeKey = "qwen-test-account", ModeKey = mode, Status = SnapshotStatus.Ok,
                    Metrics = new List<MetricValue>
                    {
                        new MetricValue { Key = "daily_remaining", Label = "今日剩余次数", Unit = "次", Value = value, ValueKind = "remaining", Status = MetricStatus.Ok }
                    }
                };
                return Task.FromResult(snap);
            }

            public Task SuspendAsync() { return Task.FromResult(0); }
            public void Dispose() { }
        }

        private sealed class QwenPolicy : IQuotaPolicy
        {
            public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
            {
                var d = new QuotaDecision();
                var cur = current.GetMetric("daily_remaining");
                if (cur == null || !cur.IsUsable) { d.State = SustainedState.Offline; return d; }
                if (cur.Value.Value <= 10) { d.State = SustainedState.Low; d.AttentionKeys.Add("daily_remaining"); }
                else d.State = SustainedState.Normal;
                if (previous != null && previous.ScopeKey == current.ScopeKey && previous.ModeKey == current.ModeKey)
                {
                    var prev = previous.GetMetric("daily_remaining");
                    if (prev != null && prev.IsUsable && cur.Value.Value < prev.Value.Value - 0.0001)
                    {
                        d.HasConsumption = true;
                        d.Deltas.Add(new MetricDelta { Key = "daily_remaining", Label = "今日剩余次数", Delta = prev.Value.Value - cur.Value.Value, Unit = "次", NewValue = cur.Value });
                    }
                }
                else d.IsBaselineOnly = true;
                return d;
            }
        }

        private sealed class QwenView : ICharacterView, IActionTiming
        {
            public void Draw(IDrawSurface surface, CharacterFrame frame)
            {
                using (var b = new System.Drawing.SolidBrush(System.Drawing.Color.LightSeaGreen))
                    surface.Graphics.FillRectangle(b, 10, 10, 40, 40);
            }
            public void Dispose() { }
            public int GetActionDurationMs(ShortActionKind kind) { return 100; }
        }
    }
}
