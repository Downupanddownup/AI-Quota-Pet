using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;

namespace AiQuotaPet.Tests
{
    public sealed class ScriptedStep
    {
        public QuotaSnapshot Snapshot;
        public int DelayMs;
        public int RepeatForever;
    }

    public sealed class FakeQuotaProvider : IQuotaProvider
    {
        private readonly object _gate = new object();
        private readonly Queue<ScriptedStep> _queue = new Queue<ScriptedStep>();
        private ScriptedStep _fallback = new ScriptedStep { Snapshot = MakeSnap("alpha", 20, 30), DelayMs = 10 };
        private int _active;

        public int TotalCalls;
        public int MaxConcurrent;
        public int SuspendCount;
        public int DisposeCount;

        public void Enqueue(QuotaSnapshot snap, int delayMs)
        {
            lock (_gate) _queue.Enqueue(new ScriptedStep { Snapshot = snap, DelayMs = delayMs });
        }

        public void SetFallback(QuotaSnapshot snap, int delayMs)
        {
            lock (_gate) _fallback = new ScriptedStep { Snapshot = snap, DelayMs = delayMs };
        }

        public async Task<QuotaSnapshot> ReadAsync(CancellationToken cancellation)
        {
            ScriptedStep step;
            lock (_gate)
            {
                step = _queue.Count > 0 ? _queue.Dequeue() : _fallback;
            }
            TotalCalls++;
            int now = Interlocked.Increment(ref _active);
            int prevMax;
            do { prevMax = MaxConcurrent; } while (now > prevMax && Interlocked.CompareExchange(ref MaxConcurrent, now, prevMax) != prevMax);
            try
            {
                if (step.DelayMs > 0) await Task.Delay(step.DelayMs, cancellation).ConfigureAwait(false);
                cancellation.ThrowIfCancellationRequested();
                var copy = step.Snapshot.Clone();
                copy.ObservedAtUtc = DateTime.UtcNow;
                return copy;
            }
            finally { Interlocked.Decrement(ref _active); }
        }

        public Task SuspendAsync()
        {
            Interlocked.Increment(ref SuspendCount);
            return Task.FromResult(0);
        }

        public void Dispose() { Interlocked.Increment(ref DisposeCount); }

        public static QuotaSnapshot MakeSnap(string agentId, double longUsed, double shortUsed)
        {
            return new QuotaSnapshot
            {
                AgentId = agentId,
                ScopeKey = "test-scope",
                ModeKey = "test-mode",
                Status = SnapshotStatus.Ok,
                Metrics = new List<MetricValue>
                {
                    new MetricValue { Key = "long_used", Label = "长周期已用", Unit = "%", Value = longUsed, ValueKind = "used", PeriodMinutes = 10080, ResetsAtUtc = DateTime.UtcNow.AddDays(4), Status = MetricStatus.Ok },
                    new MetricValue { Key = "long_remaining", Label = "长周期剩余", Unit = "%", Value = 100 - longUsed, ValueKind = "remaining", PeriodMinutes = 10080, ResetsAtUtc = DateTime.UtcNow.AddDays(4), Status = MetricStatus.Ok },
                    new MetricValue { Key = "short_used", Label = "5小时已用", Unit = "%", Value = shortUsed, ValueKind = "used", PeriodMinutes = 300, ResetsAtUtc = DateTime.UtcNow.AddHours(2), Status = MetricStatus.Ok }
                }
            };
        }
    }

    public sealed class FakeCharacterView : ICharacterView, IActionTiming, ICanvasLayoutInfo, IMirrorPolicy
    {
        public int DrawCalls;
        public void Draw(IDrawSurface surface, CharacterFrame frame) { DrawCalls++; }
        public void Dispose() { }
        public int GetActionDurationMs(ShortActionKind kind) { return kind == ShortActionKind.Enter ? 80 : 120; }
        public int LayoutCanvasWidth { get { return 1200; } }
        public int LayoutCanvasHeight { get { return 1100; } }
        public bool ResolveMirror(string dockMode, bool flipExtra) { return flipExtra; }
    }

    public sealed class FakeAgentModule : IAgentModule
    {
        private readonly AgentDescriptor _desc;
        public FakeQuotaProvider Provider { get; private set; }
        public FakeCharacterView View { get; private set; }
        public int CreateProviderCount;
        public int CreateViewCount;

        public FakeAgentModule(string id, string displayName, string processName, bool createProviderLazilySafe)
        {
            _desc = new AgentDescriptor { Id = id, DisplayName = displayName, ProcessNames = new List<string> { processName }, DefaultSizePx = 454 };
            _desc.RequiredMetricKeys.Add("long_used");
            Provider = new FakeQuotaProvider();
        }

        public AgentDescriptor Describe() { return _desc; }
        public IQuotaProvider CreateProvider() { CreateProviderCount++; return Provider; }
        public IQuotaPolicy CreatePolicy() { return new DefaultFakePolicy(); }
        public ICharacterView CreateView(IAssetSource assets) { CreateViewCount++; View = new FakeCharacterView(); return View; }
    }

    public sealed class DefaultFakePolicy : IQuotaPolicy
    {
        public QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current)
        {
            return Core.QuotaComparer.Evaluate(previous, current, 10.0, new[] { "long_used", "short_used" }, false);
        }
    }
}
