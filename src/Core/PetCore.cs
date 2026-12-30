using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;
using AiQuotaPet.Storage;

namespace AiQuotaPet.Core
{
    public enum SelectionSource
    {
        Auto = 0,
        Manual = 1,
        Startup = 2
    }

    internal sealed class RuntimeSlot
    {
        public IAgentModule Module;
        public AgentDescriptor Descriptor;
        public IQuotaPolicy Policy;
        public IQuotaProvider Provider;
        public ICharacterView View;
        public bool Enabled = true;
        public QuotaSnapshot LastDisplaySnapshot;
        public QuotaSnapshot LastGoodBaseline;
        public SustainedState State = SustainedState.Normal;
        public List<string> AttentionKeys = new List<string>();
        public bool ExhaustedExplicit;
        public bool IsUpdating;
        public bool IsStale;
        public bool RefreshAgainRequested;
        public int RequestSeq;
        public CancellationTokenSource ActiveCts;
        public DateTime NextRefreshUtc = DateTime.MinValue;
        public int PeriodicRefreshSeconds = 30;
    }

    internal sealed class PreviewStep
    {
        public int AtMs;
        public bool Applied;
        public SustainedState? State;
        public double LongUsed = -1;
        public double ShortUsed = -1;
        public bool MakeMissing;
        public ShortActionKind Action = ShortActionKind.None;
        public string DeltaText = "";
        public bool ExhaustedExplicit;
    }

    public sealed class PetCore : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Dictionary<string, RuntimeSlot> _slots = new Dictionary<string, RuntimeSlot>();
        private readonly List<IAgentModule> _modules = new List<IAgentModule>();
        private readonly IWindowMatcher _matcher;
        private readonly IAssetSource _assets;
        private readonly SettingsStore _settingsStore;
        private readonly PetSettings _settings;

        private string _currentAgentId;
        private string _lastActiveEnabledId;
        private long _activationSeq;
        private bool _disposed;

        private ShortActionKind _shortAction = ShortActionKind.None;
        private ShortActionKind? _pendingAction;
        private DateTime _shortStartedUtc;
        private int _shortDurationMs = 700;
        private string _shortDeltaText = "";
        private string _pendingDeltaText = "";

        private bool _manualHold;
        private DateTime _manualSelectedUtc = DateTime.MinValue;
        private bool _manualRestoreConsumed;
        private IntPtr _manualBaselineHwnd = IntPtr.Zero;

        private bool _previewActive;
        private string _previewAgentId;
        private QuotaSnapshot _previewSnapshot;
        private SustainedState _previewState = SustainedState.Normal;
        private bool _previewExhausted;
        private List<string> _previewAttention = new List<string>();
        private ShortActionKind _previewAction = ShortActionKind.None;
        private bool _previewFreeze;
        private float _previewFreezeProgress = 0.4f;
        private DateTime _previewTimelineStartUtc;
        private DateTime _previewActionStartedUtc;
        private string _previewDeltaText = "";
        private bool _previewStale;
        private List<PreviewStep> _previewSteps = new List<PreviewStep>();

        public bool AutoRefreshEnabled { get; set; }
        public event Action StateChanged;
        public event Action<string> SafeLogMessage;

        public PetCore(IEnumerable<IAgentModule> modules, IWindowMatcher matcher, IAssetSource assets, SettingsStore settingsStore)
        {
            _matcher = matcher;
            _assets = assets;
            _settingsStore = settingsStore;
            _settings = settingsStore != null ? settingsStore.Load() : new PetSettings();
            AutoRefreshEnabled = true;

            foreach (var m in modules)
            {
                if (_slots.ContainsKey(m.Describe().Id)) throw new InvalidOperationException("Duplicate agent id");
                _modules.Add(m);
                var d = m.Describe();
                var slot = new RuntimeSlot
                {
                    Module = m,
                    Descriptor = d,
                    Policy = m.CreatePolicy(),
                    Enabled = _settings.IsEnabled(d.Id, true)
                };
                _slots.Add(d.Id, slot);
            }
        }

        public string CurrentAgentId { get { lock (_gate) return _currentAgentId; } }
        public int SizePx { get { lock (_gate) return _settings.SizePx; } }
        public string DockMode { get { lock (_gate) return _settings.DockMode; } }
        public bool Flip { get { lock (_gate) return _settings.Flip; } }
        public bool IsPreviewActive { get { lock (_gate) return _previewActive; } }
        public bool HasActiveAnimation
        {
            get
            {
                lock (_gate)
                {
                    if (_previewActive) return _previewAction != ShortActionKind.None && !_previewFreeze;
                    return _shortAction != ShortActionKind.None;
                }
            }
        }

        public bool ShouldShowWindow
        {
            get { lock (_gate) return _previewActive || (_currentAgentId != null && HasEnabledSlots()); }
        }

        public IList<AgentDescriptor> GetAllDescriptors()
        {
            lock (_gate)
            {
                var list = new List<AgentDescriptor>();
                foreach (var m in _modules) list.Add(m.Describe());
                return list;
            }
        }

        public IList<AgentDescriptor> GetEnabledDescriptors()
        {
            lock (_gate) return GetEnabledDescriptorsNoLock();
        }

        private List<AgentDescriptor> GetEnabledDescriptorsNoLock()
        {
            var list = new List<AgentDescriptor>();
            foreach (var slot in _slots.Values) if (slot.Enabled) list.Add(slot.Descriptor);
            // Keep registration order for stable menus.
            var ordered = new List<AgentDescriptor>();
            foreach (var m in _modules) foreach (var d in list) if (d.Id == m.Describe().Id) { ordered.Add(d); break; }
            return ordered;
        }

        public bool IsAgentEnabled(string agentId)
        {
            lock (_gate) { RuntimeSlot s; return _slots.TryGetValue(agentId, out s) && s.Enabled; }
        }

        public void StartupSelect(string preferredAgentId)
        {
            lock (_gate)
            {
                if (_disposed) return;
                string target = null;
                if (!string.IsNullOrEmpty(preferredAgentId) && _slots.ContainsKey(preferredAgentId) && _slots[preferredAgentId].Enabled)
                    target = preferredAgentId;
                if (target == null && !string.IsNullOrEmpty(_settings.LastAgentId) && _slots.ContainsKey(_settings.LastAgentId) && _slots[_settings.LastAgentId].Enabled)
                    target = _settings.LastAgentId;
                if (target == null) foreach (var d in GetEnabledDescriptorsNoLock()) { target = d.Id; break; }
                if (target != null) SwitchToNoLock(target, SelectionSource.Startup);
            }
            BeginRefreshCurrent();
            RaiseStateChanged();
        }

        public void OnWindowFacts(WindowFacts w)
        {
            if (w == null || w.IsOwnWindow) return;
            SelectionSource source = SelectionSource.Auto;
            string target = null;
            bool changed = false;

            lock (_gate)
            {
                if (_disposed) return;
                if (_previewActive)
                {
                    var mPreview = _matcher.Match(w, GetEnabledDescriptorsNoLock());
                    if (mPreview.Kind == MatchKind.Hit && mPreview.AgentId != _previewAgentId && _slots.ContainsKey(mPreview.AgentId) && _slots[mPreview.AgentId].Enabled)
                    {
                        ClearPreviewNoLock();
                    }
                    else return; // Non-target windows or same-role events keep the user's preview inspection.
                }

                if (_manualHold)
                {
                    if ((DateTime.UtcNow - _manualSelectedUtc).TotalMilliseconds < 450) return;
                    if (w.Handle == _manualBaselineHwnd)
                    {
                        if (!_manualRestoreConsumed)
                        {
                            _manualRestoreConsumed = true;
                            return; // Menu-close focus restoration ignored once.
                        }
                        return;
                    }
                    _manualHold = false; // User moved focus to another real window.
                }

                var match = _matcher.Match(w, GetEnabledDescriptorsNoLock());
                if (match.Kind == MatchKind.Hit && !string.IsNullOrEmpty(match.AgentId) && _slots[match.AgentId].Enabled)
                {
                    if (match.AgentId != _currentAgentId)
                    {
                        SwitchToNoLock(match.AgentId, source);
                        changed = true;
                    }
                    target = match.AgentId;
                }
            }

            if (target != null && changed)
            {
                BeginRefreshCurrent();
                RaiseStateChanged();
            }
        }

        public bool SelectManual(string agentId, IntPtr baselineForegroundHwnd)
        {
            bool ok = false;
            lock (_gate)
            {
                RuntimeSlot slot;
                if (_disposed || !_slots.TryGetValue(agentId, out slot) || !slot.Enabled) return false;
                _manualHold = true;
                _manualSelectedUtc = DateTime.UtcNow;
                _manualBaselineHwnd = baselineForegroundHwnd;
                _manualRestoreConsumed = false;
                if (_previewActive) ClearPreviewNoLock();

                if (agentId != _currentAgentId)
                {
                    SwitchToNoLock(agentId, SelectionSource.Manual);
                    ok = true;
                }
                else ok = true;
            }
            if (ok)
            {
                BeginRefreshCurrent();
                RaiseStateChanged();
            }
            return ok;
        }

        private void SwitchToNoLock(string targetId, SelectionSource source)
        {
            RuntimeSlot prev;
            if (!string.IsNullOrEmpty(_currentAgentId) && _slots.TryGetValue(_currentAgentId, out prev))
            {
                if (prev.ActiveCts != null) { try { prev.ActiveCts.Cancel(); } catch { } }
                prev.RequestSeq++;
                var oldProvider = prev.Provider;
                if (oldProvider != null) SuspendProviderAsync(oldProvider);
            }

            _activationSeq++;
            _currentAgentId = targetId;
            _lastActiveEnabledId = targetId;
            _settings.LastAgentId = targetId;
            _shortAction = ShortActionKind.None;
            _pendingAction = null;
            _shortDeltaText = "";
            _pendingDeltaText = "";

            var sl = SafeLogMessage;
            if (sl != null) sl("switch role=" + targetId + " source=" + source.ToString());

            RuntimeSlot next = _slots[targetId];
            EnsureViewNoLock(next);
            next.NextRefreshUtc = DateTime.UtcNow.AddSeconds(next.PeriodicRefreshSeconds);

            if (source != SelectionSource.Startup && next.View != null)
            {
                _shortAction = ShortActionKind.Enter;
                _shortStartedUtc = DateTime.UtcNow;
                _shortDurationMs = next.View is IActionTiming ? ((IActionTiming)next.View).GetActionDurationMs(ShortActionKind.Enter) : 680;
            }

            if (_settingsStore != null) _settingsStore.Save(_settings);
        }

        private static void SuspendProviderAsync(IQuotaProvider provider)
        {
            if (provider == null) return;
            Task.Factory.StartNew(() =>
            {
                try { provider.SuspendAsync().GetAwaiter().GetResult(); }
                catch { }
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default);
        }

        public void RefreshCurrentNow()
        {
            lock (_gate) { if (_previewActive) ClearPreviewNoLock(); }
            BeginRefreshCurrent(true);
        }

        private void BeginRefreshCurrent()
        {
            BeginRefreshCurrent(false);
        }

        private void BeginRefreshCurrent(bool forceManual)
        {
            string agentId;
            RuntimeSlot slot;
            CancellationTokenSource cts;
            IQuotaProvider provider;
            long activation;
            int requestId;

            lock (_gate)
            {
                if (_disposed || string.IsNullOrEmpty(_currentAgentId)) return;
                agentId = _currentAgentId;
                slot = _slots[agentId];
                if (!slot.Enabled) return;
                if (slot.IsUpdating)
                {
                    if (forceManual) slot.RefreshAgainRequested = true;
                    return;
                }
                EnsureProviderNoLock(slot);
                provider = slot.Provider;
                cts = new CancellationTokenSource();
                slot.ActiveCts = cts;
                slot.IsUpdating = true;
                requestId = ++slot.RequestSeq;
                slot.PeriodicRefreshSeconds = 30;
                activation = _activationSeq;
                RaiseStateChanged();
            }

            Task.Factory.StartNew(async () =>
            {
                QuotaSnapshot result = null;
                Exception failure = null;
                try { result = await provider.ReadAsync(cts.Token).ConfigureAwait(false); }
                catch (Exception ex) { failure = ex; }

                bool runAgain = false;
                bool applyChanged = false;
                lock (_gate)
                {
                    bool stillOwner = object.ReferenceEquals(slot.ActiveCts, cts) && slot.RequestSeq == requestId &&
                                      !object.ReferenceEquals(cts, null) && !cts.IsCancellationRequested &&
                                      _currentAgentId == agentId && activation == _activationSeq && !_disposed;

                    if (object.ReferenceEquals(slot.ActiveCts, cts))
                    {
                        slot.ActiveCts = null;
                        slot.IsUpdating = false;
                    }

                    if (stillOwner && failure != null && !(failure is OperationCanceledException))
                        result = QuotaSnapshot.Failed(agentId, SnapshotStatus.Unavailable, "provider_exception");

                    if (stillOwner && result != null)
                    {
                        ApplySnapshotNoLock(slot, result);
                        applyChanged = true;
                        if (slot.RefreshAgainRequested)
                        {
                            slot.RefreshAgainRequested = false;
                            runAgain = true;
                        }
                    }
                    else if (slot.RefreshAgainRequested && _currentAgentId == agentId && !_disposed)
                    {
                        slot.RefreshAgainRequested = false;
                        runAgain = true;
                    }
                }

                try { cts.Dispose(); } catch { }
                if (runAgain) BeginRefreshCurrent(true);
                if (applyChanged) RaiseStateChanged();
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
        }

        private void ApplySnapshotNoLock(RuntimeSlot slot, QuotaSnapshot result)
        {
            if (result.AgentId != slot.Descriptor.Id) result.AgentId = slot.Descriptor.Id;
            var decision = slot.Policy.Evaluate(slot.LastGoodBaseline, result);
            slot.State = decision.State;
            slot.AttentionKeys = new List<string>(decision.AttentionKeys);
            slot.ExhaustedExplicit = decision.State == SustainedState.Exhausted;
            slot.NextRefreshUtc = DateTime.UtcNow.AddSeconds(slot.PeriodicRefreshSeconds);

            if (result.HasUsableMetrics)
            {
                slot.IsStale = false;
                slot.LastGoodBaseline = QuotaComparer.MergeBaseline(slot.LastGoodBaseline, result);
                slot.LastDisplaySnapshot = result.Clone();
            }
            else if (result.Status != SnapshotStatus.NotLoggedIn && slot.LastGoodBaseline != null && slot.LastGoodBaseline.HasUsableMetrics)
            {
                // Transient failure: keep last good numbers marked stale, never turn unknown into zero.
                slot.IsStale = true;
                var display = slot.LastGoodBaseline.Clone();
                foreach (var m in display.Metrics) if (m.Value.HasValue) m.Status = MetricStatus.Stale;
                display.Status = result.Status;
                display.ErrorCode = result.ErrorCode;
                display.ObservedAtUtc = result.ObservedAtUtc;
                slot.LastDisplaySnapshot = display;
                slot.State = SustainedState.Offline;
            }
            else
            {
                slot.IsStale = true;
                slot.LastDisplaySnapshot = result.Clone();
            }

            if (slot.State == SustainedState.Offline && _shortAction == ShortActionKind.Consume)
            {
                _shortAction = ShortActionKind.None;
                _pendingAction = null;
            }

            if (decision.HasConsumption && slot.State != SustainedState.Offline)
            {
                string deltaText = FormatDeltas(decision.Deltas);
                if (_shortAction != ShortActionKind.None)
                {
                    _pendingAction = ShortActionKind.Consume;
                    _pendingDeltaText = string.IsNullOrEmpty(_pendingDeltaText) ? deltaText : (_pendingDeltaText + " / " + deltaText);
                    if (_pendingDeltaText.Length > 48) _pendingDeltaText = _pendingDeltaText.Substring(0, 48);
                }
                else StartConsumeActionNoLock(deltaText);
            }
        }

        private void StartConsumeActionNoLock(string deltaText)
        {
            _shortAction = ShortActionKind.Consume;
            _shortStartedUtc = DateTime.UtcNow;
            _shortDeltaText = deltaText ?? "";
            RuntimeSlot s = _slots[_currentAgentId];
            EnsureViewNoLock(s);
            _shortDurationMs = s.View is IActionTiming ? ((IActionTiming)s.View).GetActionDurationMs(ShortActionKind.Consume) : 850;
        }

        private static string FormatDeltas(List<MetricDelta> deltas)
        {
            if (deltas == null || deltas.Count == 0) return "";
            var parts = new List<string>();
            foreach (var d in deltas)
            {
                string shortLabel = d.Label.Replace("小时", "h");
                string sign = d.Delta >= 0 ? "+" : "";
                string val = sign + TrimZero(d.Delta) + (d.Unit ?? "");
                parts.Add(shortLabel + " " + val);
            }
            return string.Join(" · ", parts.ToArray());
        }

        private static string TrimZero(double v) { return Math.Round(v, 2).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture); }

        public void Tick()
        {
            bool changed = false;
            string refreshTarget = null;

            lock (_gate)
            {
                if (_disposed) return;
                DateTime now = DateTime.UtcNow;

                if (_previewActive)
                {
                    if (!_previewFreeze)
                    {
                        if (_previewAction != ShortActionKind.None)
                        {
                            double elapsed = (now - _previewActionStartedUtc).TotalMilliseconds;
                            int dur = 800;
                            RuntimeSlot ps; if (_slots.TryGetValue(_previewAgentId, out ps) && ps.View != null && ps.View is IActionTiming)
                                dur = ((IActionTiming)ps.View).GetActionDurationMs(_previewAction);
                            if (elapsed >= dur)
                            {
                                _previewAction = ShortActionKind.None;
                                _previewDeltaText = "";
                                changed = true;
                            }
                        }
                        int nowMs = (int)(now - _previewTimelineStartUtc).TotalMilliseconds;
                        foreach (var step in _previewSteps)
                        {
                            if (!step.Applied && step.AtMs <= nowMs)
                            {
                                step.Applied = true;
                                ApplyPreviewStepNoLock(step);
                                changed = true;
                            }
                        }
                    }
                }
                else
                {
                    if (_shortAction != ShortActionKind.None && (now - _shortStartedUtc).TotalMilliseconds >= _shortDurationMs)
                    {
                        if (_pendingAction.HasValue)
                        {
                            _shortAction = _pendingAction.Value;
                            _pendingAction = null;
                            _shortStartedUtc = now;
                            _shortDeltaText = _pendingDeltaText;
                            _pendingDeltaText = "";
                            RuntimeSlot s = _slots[_currentAgentId];
                            _shortDurationMs = s.View is IActionTiming ? ((IActionTiming)s.View).GetActionDurationMs(_shortAction) : 850;
                        }
                        else
                        {
                            _shortAction = ShortActionKind.None;
                            _shortDeltaText = "";
                        }
                        changed = true;
                    }

                    if (AutoRefreshEnabled && !string.IsNullOrEmpty(_currentAgentId) && _previewActive == false)
                    {
                        var cur = _slots[_currentAgentId];
                        if (cur.Enabled && !cur.IsUpdating && cur.NextRefreshUtc <= now) refreshTarget = _currentAgentId;
                    }
                }
            }

            if (refreshTarget != null) BeginRefreshCurrent(false);
            if (changed) RaiseStateChanged();
        }

        public void EnableAgent(string agentId, bool enabled, WindowFacts currentForeground)
        {
            bool needSelect = false;
            lock (_gate)
            {
                RuntimeSlot slot;
                if (_disposed || !_slots.TryGetValue(agentId, out slot)) return;
                slot.Enabled = enabled;
                _settings.Enabled[agentId] = enabled;
                if (_settingsStore != null) _settingsStore.Save(_settings);

                if (!enabled)
                {
                    slot.RequestSeq++;
                    if (slot.ActiveCts != null) { try { slot.ActiveCts.Cancel(); } catch { } }
                    slot.ActiveCts = null;
                    slot.IsUpdating = false;
                    if (slot.Provider != null) SuspendProviderAsync(slot.Provider);
                    if (slot.View != null) { slot.View.Dispose(); slot.View = null; }
                    _shortAction = ShortActionKind.None;
                    _pendingAction = null;

                    if (_currentAgentId == agentId)
                    {
                        _activationSeq++;
                        _currentAgentId = null;
                        needSelect = true;
                    }
                }
                else if (_currentAgentId == null)
                {
                    needSelect = true;
                }
            }

            if (needSelect)
            {
                string chosen = ResolveFallbackAfterEnableChange(currentForeground);
                lock (_gate)
                {
                    if (chosen != null)
                    {
                        SwitchToNoLock(chosen, SelectionSource.Auto);
                        BeginRefreshCurrent();
                    }
                }
            }
            RaiseStateChanged();
        }

        private string ResolveFallbackAfterEnableChange(WindowFacts currentForeground)
        {
            lock (_gate)
            {
                if (currentForeground != null)
                {
                    var m = _matcher.Match(currentForeground, GetEnabledDescriptorsNoLock());
                    if (m.Kind == MatchKind.Hit && !string.IsNullOrEmpty(m.AgentId) && _slots[m.AgentId].Enabled) return m.AgentId;
                }
                if (!string.IsNullOrEmpty(_lastActiveEnabledId) && _slots[_lastActiveEnabledId].Enabled) return _lastActiveEnabledId;
                if (!string.IsNullOrEmpty(_settings.LastAgentId) && _slots[_settings.LastAgentId].Enabled) return _settings.LastAgentId;
                foreach (var d in GetEnabledDescriptorsNoLock()) return d.Id;
                return null;
            }
        }

        public void SetSizePx(int px)
        {
            lock (_gate)
            {
                if (px < 240) px = 240;
                if (px > 1400) px = 1400;
                _settings.SizePx = px;
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
            RaiseStateChanged();
        }

        public void SetDockMode(string mode)
        {
            if (mode != "left" && mode != "right" && mode != "none") return;
            lock (_gate)
            {
                _settings.DockMode = mode;
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
            RaiseStateChanged();
        }

        public void SaveFreePosition(int x, int y)
        {
            lock (_gate)
            {
                _settings.FreeX = x;
                _settings.FreeY = y;
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
        }

        public void SetFlip(bool flip)
        {
            lock (_gate)
            {
                _settings.Flip = flip;
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
            RaiseStateChanged();
        }

        public int? FreeX { get { lock (_gate) return _settings.FreeX; } }
        public int? FreeY { get { lock (_gate) return _settings.FreeY; } }

        // ---------------- Preview / performance test mode ----------------

        public void PreviewScenario(string scenarioId)
        {
            PreviewScenarioCore(scenarioId, null);
        }

        public void PreviewScenarioForAgent(string agentId, string scenarioId)
        {
            if (string.IsNullOrEmpty(agentId)) throw new ArgumentException("agentId required", "agentId");
            PreviewScenarioCore(scenarioId, agentId);
        }

        private void PreviewScenarioCore(string scenarioId, string explicitAgentId)
        {
            lock (_gate)
            {
                string target;
                if (!string.IsNullOrEmpty(explicitAgentId))
                {
                    if (!_slots.ContainsKey(explicitAgentId)) throw new ArgumentException("Unknown preview agent: " + explicitAgentId, "explicitAgentId");
                    target = explicitAgentId;
                }
                else
                {
                    target = !string.IsNullOrEmpty(_currentAgentId) ? _currentAgentId : null;
                    if (target == null) foreach (var d in GetEnabledDescriptorsNoLock()) { target = d.Id; break; }
                    if (target == null) foreach (var m in _modules) { target = m.Describe().Id; break; }
                    if (target == null) return;
                }

                _previewActive = true;
                _previewAgentId = target;
                EnsureViewNoLock(_slots[target]);
                _previewTimelineStartUtc = DateTime.UtcNow;
                _previewActionStartedUtc = DateTime.UtcNow;
                _previewSteps = new List<PreviewStep>();
                _previewAction = ShortActionKind.None;
                _previewFreeze = false;
                _previewFreezeProgress = 0.4f;
                _previewDeltaText = "";
                _previewStale = false;

                switch (scenarioId)
                {
                    case "normal":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        break;
                    case "low":
                    case "stress_57_98":
                        SetPreviewSnapshotNoLock(43, 98, false, false, "short_used");
                        break;
                    case "exhausted":
                        SetPreviewSnapshotNoLock(100, 100, false, true, "long_used,short_used");
                        break;
                    case "offline":
                        SetPreviewSnapshotNoLock(0, 0, true, false, null);
                        break;
                    case "enter_freeze":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        _previewAction = ShortActionKind.Enter; _previewFreeze = true; _previewFreezeProgress = 0.55f;
                        break;
                    case "enter_play":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        _previewAction = ShortActionKind.Enter;
                        break;
                    case "consume_freeze":
                        SetPreviewSnapshotNoLock(43, 34, false, false, null);
                        _previewAction = ShortActionKind.Consume; _previewFreeze = true; _previewFreezeProgress = 0.35f;
                        _previewDeltaText = "5h +3%";
                        break;
                    case "consume_play":
                        SetPreviewSnapshotNoLock(43, 34, false, false, null);
                        _previewAction = ShortActionKind.Consume;
                        _previewDeltaText = "5h +3%";
                        break;
                    case "enter_low":
                        SetPreviewSnapshotNoLock(43, 98, false, false, "short_used");
                        _previewAction = ShortActionKind.Enter;
                        break;
                    case "wallet":
                        SetPreviewSnapshotNoLock(100, 31, false, false, null);
                        _previewSnapshot.ModeKey = "extra_cny";
                        SetPreviewMetric("extra_balance", 23.45, "¥", "remaining", null);
                        break;
                    case "partial_missing":
                        SetPreviewSnapshotNoLock(0, 31, false, false, null);
                        var lm = _previewSnapshot.GetMetric("long_used"); if (lm != null) { lm.Value = null; lm.Status = MetricStatus.Missing; }
                        var rm = _previewSnapshot.GetMetric("long_remaining"); if (rm != null) { rm.Value = null; rm.Status = MetricStatus.Missing; }
                        break;
                    case "short_missing":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        var sm = _previewSnapshot.GetMetric("short_used"); if (sm != null) { sm.Value = null; sm.Status = MetricStatus.Missing; }
                        break;
                    case "precision":
                        SetPreviewSnapshotNoLock(99.99, 0.01, false, false, null);
                        break;
                    case "short_exhausted":
                        SetPreviewSnapshotNoLock(43, 100, false, false, null);
                        break;
                    case "long_exhausted":
                        SetPreviewSnapshotNoLock(100, 31, false, false, null);
                        break;
                    case "dual_alert":
                        SetPreviewSnapshotNoLock(92, 98, false, false, null);
                        break;
                    case "not_logged_in":
                        SetPreviewSnapshotNoLock(0, 0, true, false, null);
                        _previewSnapshot.Status = SnapshotStatus.NotLoggedIn;
                        break;
                    case "stale_last":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        foreach (var pm in _previewSnapshot.Metrics) pm.Status = MetricStatus.Stale;
                        _previewStale = true;
                        break;
                    case "consume_to_exhausted":
                        SetPreviewSnapshotNoLock(43, 91, false, false, "short_used");
                        _previewSteps.Add(new PreviewStep { AtMs = 380, ShortUsed = 95, State = SustainedState.Low, Action = ShortActionKind.Consume, DeltaText = "5h +4%" });
                        _previewSteps.Add(new PreviewStep { AtMs = 1320, ShortUsed = 100, State = SustainedState.Exhausted, Action = ShortActionKind.Consume, DeltaText = "5h +5%", ExhaustedExplicit = true });
                        break;
                    case "offline_recover":
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        _previewSteps.Add(new PreviewStep { AtMs = 350, MakeMissing = true, State = SustainedState.Offline });
                        _previewSteps.Add(new PreviewStep { AtMs = 2100, LongUsed = 43, ShortUsed = 31, State = SustainedState.Normal });
                        break;
                    case "switch_interrupt":
                        SetPreviewSnapshotNoLock(43, 34, false, false, null);
                        _previewAction = ShortActionKind.Consume; _previewDeltaText = "5h +3%";
                        _previewSteps.Add(new PreviewStep { AtMs = 230, LongUsed = 43, ShortUsed = 98, State = SustainedState.Low, Action = ShortActionKind.Enter });
                        break;
                    default:
                        SetPreviewSnapshotNoLock(43, 31, false, false, null);
                        break;
                }
            }
            RaiseStateChanged();
        }

        public void ExitPreview()
        {
            lock (_gate)
            {
                if (!_previewActive) return;
                ClearPreviewNoLock();
            }
            RaiseStateChanged();
        }

        private void ClearPreviewNoLock()
        {
            _previewActive = false;
            _previewSteps = new List<PreviewStep>();
            _previewAction = ShortActionKind.None;
            _previewSnapshot = null;
        }

        private void ApplyPreviewStepNoLock(PreviewStep step)
        {
            if (step.MakeMissing)
            {
                SetPreviewSnapshotNoLock(0, 0, true, false, null);
            }
            else if (step.LongUsed >= 0 || step.ShortUsed >= 0)
            {
                double lu = step.LongUsed >= 0 ? step.LongUsed : GetPreviewMetricValue("long_used", 43);
                double su = step.ShortUsed >= 0 ? step.ShortUsed : GetPreviewMetricValue("short_used", 31);
                string att = step.State == SustainedState.Low ? "short_used" : null;
                SetPreviewSnapshotNoLock(lu, su, false, step.ExhaustedExplicit, att);
            }
            if (step.State.HasValue) _previewState = step.State.Value;
            if (step.Action != ShortActionKind.None)
            {
                _previewAction = step.Action;
                _previewActionStartedUtc = DateTime.UtcNow;
                _previewDeltaText = step.DeltaText;
            }
        }

        private double GetPreviewMetricValue(string key, double fallback)
        {
            var m = _previewSnapshot != null ? _previewSnapshot.GetMetric(key) : null;
            return m != null && m.Value.HasValue ? m.Value.Value : fallback;
        }

        private void SetPreviewSnapshotNoLock(double longUsed, double shortUsed, bool missing, bool exhausted, string attentionCsv)
        {
            var snap = new QuotaSnapshot
            {
                AgentId = _previewAgentId,
                ScopeKey = "preview",
                ModeKey = "preview",
                ObservedAtUtc = DateTime.UtcNow,
                Status = missing ? SnapshotStatus.Unavailable : SnapshotStatus.Ok
            };
            DateTime? monthReset = DateTime.UtcNow.AddDays(12);
            DateTime? shortReset = DateTime.UtcNow.AddMinutes(187);
            if (_previewAgentId == "kimi") monthReset = DateTime.UtcNow.AddDays(18);

            snap.Metrics.Add(new MetricValue { Key = "long_used", Label = _previewAgentId == "kimi" ? "月已用" : "周已用", Unit = "%", Value = missing ? (double?)null : longUsed, ValueKind = "used", PeriodMinutes = _previewAgentId == "kimi" ? 43200 : 10080, ResetsAtUtc = monthReset, Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "long_remaining", Label = _previewAgentId == "kimi" ? "月剩余" : "周剩余", Unit = "%", Value = missing ? (double?)null : (100.0 - longUsed), ValueKind = "remaining", PeriodMinutes = _previewAgentId == "kimi" ? 43200 : 10080, ResetsAtUtc = monthReset, Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            snap.Metrics.Add(new MetricValue { Key = "short_used", Label = "5小时已用", Unit = "%", Value = missing ? (double?)null : shortUsed, ValueKind = "used", PeriodMinutes = 300, ResetsAtUtc = shortReset, Status = missing ? MetricStatus.Missing : MetricStatus.Ok });
            if (_previewAgentId == "kimi")
                snap.Metrics.Add(new MetricValue { Key = "extra_balance", Label = "额外额度", Unit = "¥", Value = missing ? (double?)null : 23.45, ValueKind = "balance", Status = missing ? MetricStatus.Missing : MetricStatus.Ok });

            _previewSnapshot = snap;
            _previewExhausted = exhausted;
            _previewAttention = new List<string>();
            if (!string.IsNullOrEmpty(attentionCsv)) _previewAttention.AddRange(attentionCsv.Split(','));

            if (missing) _previewState = SustainedState.Offline;
            else if (exhausted) { _previewState = SustainedState.Exhausted; _previewAttention.AddRange(new[] { "long_used", "short_used" }); }
            else
            {
                var slot = _slots[_previewAgentId];
                var d = slot.Policy.Evaluate(null, snap);
                _previewState = d.State;
                _previewAttention = new List<string>(d.AttentionKeys);
            }
        }

        private void SetPreviewMetric(string key, double value, string unit, string kind, DateTime? reset)
        {
            if (_previewSnapshot == null) return;
            var m = _previewSnapshot.GetMetric(key);
            if (m == null) { m = new MetricValue { Key = key }; _previewSnapshot.Metrics.Add(m); }
            m.Value = value; m.Unit = unit; m.ValueKind = kind; m.ResetsAtUtc = reset; m.Status = MetricStatus.Ok;
        }

        public void DrawCurrent(IDrawSurface surface)
        {
            ICharacterView view = null;
            CharacterFrame frame = null;
            lock (_gate)
            {
                if (_disposed) return;
                string id = _previewActive ? _previewAgentId : _currentAgentId;
                RuntimeSlot s;
                if (string.IsNullOrEmpty(id) || !_slots.TryGetValue(id, out s)) return;
                EnsureViewNoLock(s);
                view = s.View;
                frame = BuildFrameNoLock(s, id);
            }
            if (view != null && frame != null) view.Draw(surface, frame);
        }

        public CharacterFrame GetFrameSnapshot()
        {
            lock (_gate)
            {
                string id = _previewActive ? _previewAgentId : _currentAgentId;
                if (string.IsNullOrEmpty(id)) return null;
                RuntimeSlot s = _slots[id];
                EnsureViewNoLock(s);
                return BuildFrameNoLock(s, id);
            }
        }

        private CharacterFrame BuildFrameNoLock(RuntimeSlot s, string id)
        {
            bool mirror = s.View is IMirrorPolicy ? ((IMirrorPolicy)s.View).ResolveMirror(DockMode, Flip) : Flip;
            int cw = 1200, ch = 1024;
            var layoutHolder = s.View as ICanvasLayoutInfo;
            if (layoutHolder != null) { cw = layoutHolder.LayoutCanvasWidth; ch = layoutHolder.LayoutCanvasHeight; }

            if (_previewActive)
            {
                float progress = _previewFreeze ? _previewFreezeProgress : 0f;
                if (!_previewFreeze && _previewAction != ShortActionKind.None)
                {
                    double dur = 800;
                    if (s.View is IActionTiming) dur = ((IActionTiming)s.View).GetActionDurationMs(_previewAction);
                    progress = (float)Math.Min(1.0, (DateTime.UtcNow - _previewActionStartedUtc).TotalMilliseconds / dur);
                }
                return new CharacterFrame
                {
                    AgentId = id,
                    Snapshot = _previewSnapshot.Clone(),
                    State = _previewState,
                    ShortAction = _previewAction,
                    ActionProgress = progress,
                    ActionDeltaText = _previewDeltaText,
                    IsUpdating = false,
                    IsStale = _previewStale,
                    IsExhaustedExplicit = _previewExhausted,
                    Mirror = mirror,
                    CanvasWidth = cw,
                    CanvasHeight = ch,
                    IsTestMode = true,
                    AttentionKeys = new List<string>(_previewAttention),
                    PreviewFreeze = _previewFreeze
                };
            }

            float p = 0;
            if (_shortAction != ShortActionKind.None)
                p = (float)Math.Min(1.0, Math.Max(0.0, (DateTime.UtcNow - _shortStartedUtc).TotalMilliseconds / Math.Max(1, _shortDurationMs)));

            return new CharacterFrame
            {
                AgentId = id,
                Snapshot = (s.LastDisplaySnapshot ?? new QuotaSnapshot { AgentId = id }).Clone(),
                State = s.State,
                ShortAction = _shortAction,
                ActionProgress = p,
                ActionDeltaText = _shortDeltaText,
                IsUpdating = s.IsUpdating,
                IsStale = s.IsStale,
                IsExhaustedExplicit = s.ExhaustedExplicit,
                Mirror = mirror,
                CanvasWidth = cw,
                CanvasHeight = ch,
                IsTestMode = false,
                AttentionKeys = new List<string>(s.AttentionKeys)
            };
        }

        private void EnsureProviderNoLock(RuntimeSlot s)
        {
            if (s.Provider == null) s.Provider = s.Module.CreateProvider();
        }

        private void EnsureViewNoLock(RuntimeSlot s)
        {
            if (s.View == null) s.View = s.Module.CreateView(_assets);
        }

        private bool HasEnabledSlots()
        {
            foreach (var s in _slots.Values) if (s.Enabled) return true;
            return false;
        }

        private void RaiseStateChanged()
        {
            var h = StateChanged;
            if (h != null) h();
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var slot in _slots.Values)
                {
                    try { if (slot.ActiveCts != null) slot.ActiveCts.Cancel(); } catch { }
                    try { if (slot.View != null) slot.View.Dispose(); } catch { }
                    try { if (slot.Provider != null) slot.Provider.Dispose(); } catch { }
                }
            }
        }

    }
}
