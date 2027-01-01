using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Threading;
using System.Threading.Tasks;
using AiQuotaPet.Contracts;
using AiQuotaPet.Presentation;
using AiQuotaPet.Storage;
using AiQuotaPet.Windows;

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
        public string ActiveSkinId = "default";
        public SkinDescriptor ActiveSkin;
        public string RuntimeDisabledReason = "";
        public string RuntimeDisabledMessage = "";
        public string LastSkinNotice = "";
        public bool Enabled = true;
        public QuotaSnapshot LastDisplaySnapshot;
        public QuotaSnapshot LastGoodBaseline;
        public SustainedState State = SustainedState.Normal;
        public List<string> AttentionKeys = new List<string>();
        public bool ExhaustedExplicit;
        public bool IsUpdating;
        public bool IsStale;
        public bool RefreshAgainRequested;
        public bool PendingAutoRefresh;
        public long ActiveRequestActivation;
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

    internal sealed class HeldShortAction
    {
        public ShortActionKind Kind;
        public string DeltaText = "";
    }

    public sealed class PetCore : IDisposable
    {
        private readonly object _gate = new object();
        private readonly object _viewSync = new object();
        private readonly SkinCatalog _skinCatalog = new SkinCatalog();
        private readonly List<string> _pendingNotices = new List<string>();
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
        private bool _windowVisible = true;

        private ShortActionKind _shortAction = ShortActionKind.None;
        private int? _sizePreviewPx;
        private ShortActionKind? _pendingAction;
        private bool _shortActionHold;
        private readonly List<HeldShortAction> _heldShortActions = new List<HeldShortAction>();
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
        public event Action<string> NoticeRequested;

        public PetCore(IEnumerable<IAgentModule> modules, IWindowMatcher matcher, IAssetSource assets, SettingsStore settingsStore)
            : this(modules, matcher, assets, settingsStore, null)
        {
        }

        public PetCore(IEnumerable<IAgentModule> modules, IWindowMatcher matcher, IAssetSource assets, SettingsStore settingsStore, SettingsLoadInfo preloadedSettings)
        {
            _matcher = matcher;
            _assets = assets;
            _settingsStore = settingsStore;
            SettingsLoadInfo loadInfo = preloadedSettings;
            if (loadInfo == null) loadInfo = settingsStore != null ? settingsStore.LoadWithInfo() : new SettingsLoadInfo { Settings = new PetSettings(), Status = SettingsLoadStatus.MissingFile };
            _settings = loadInfo.Settings ?? new PetSettings();
            if (_settings.Skins == null) _settings.Skins = new Dictionary<string, string>();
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
                    Enabled = _settings.IsEnabled(d.Id, true),
                    ActiveSkinId = d.DefaultSkin ?? "default"
                };
                _slots.Add(d.Id, slot);
                InitializeSkinForSlotNoLock(slot, loadInfo.Status);
            }
            if (settingsStore != null) settingsStore.Save(_settings);
        }

        internal long ActivationSequence { get { lock (_gate) return _activationSeq; } }
        public string CurrentAgentId { get { lock (_gate) return _currentAgentId; } }
        public int SizePx { get { lock (_gate) return _settings.SizePx; } }
        public int? SizePreviewValue { get { lock (_gate) return _sizePreviewPx; } }
        public bool IsCustomSizeValue(int sizePx) { return !App.SizeDialogLogic.IsPreset(sizePx); }
        public string DockMode { get { lock (_gate) return _settings.DockMode; } }
        public string DockAlignMode { get { lock (_gate) return _settings.DockAlignMode; } }
        public bool Flip { get { lock (_gate) return _settings.Flip; } }
        public bool IsPreviewActive { get { lock (_gate) return _previewActive; } }
        public bool IsManualHoldActive { get { lock (_gate) return _manualHold; } }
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

        public bool IsShortActionHeld { get { lock (_gate) return _shortActionHold; } }

        /// <summary>
        /// Presentation takes ownership during a role switch. Any action already
        /// accepted for the new role is retained but its clock is reset; nothing plays until the
        /// caller commits the handoff.
        /// </summary>
        public void HoldShortActionsForHandoff()
        {
            lock (_gate)
            {
                if (_disposed) return;
                _shortActionHold = true;
                if (_shortAction != ShortActionKind.None)
                {
                    AddHeldShortActionNoLock(_shortAction, _shortDeltaText);
                    _shortAction = ShortActionKind.None;
                    _shortDeltaText = "";
                }
                if (_pendingAction.HasValue)
                {
                    AddHeldShortActionNoLock(_pendingAction.Value, _pendingDeltaText);
                    _pendingAction = null;
                    _pendingDeltaText = "";
                }
            }
        }

        /// <summary>Starts the first queued intent from zero after the presentation handoff.</summary>
        public void ReleaseShortActionsForHandoff()
        {
            lock (_gate)
            {
                if (!_shortActionHold) return;
                _shortActionHold = false;
                StartNextHeldShortActionNoLock();
            }
        }

        /// <summary>Drops intents that belonged to an interrupted transition without playing them.</summary>
        public void CancelShortActionsForHandoff()
        {
            lock (_gate)
            {
                _heldShortActions.Clear();
                _shortActionHold = false;
            }
        }

        private void AddHeldShortActionNoLock(ShortActionKind kind, string deltaText)
        {
            if (kind == ShortActionKind.None) return;
            _heldShortActions.Add(new HeldShortAction { Kind = kind, DeltaText = deltaText ?? "" });
        }

        private void StartNextHeldShortActionNoLock()
        {
            if (_shortAction != ShortActionKind.None || _pendingAction.HasValue || _heldShortActions.Count == 0) return;
            HeldShortAction first = _heldShortActions[0];
            _heldShortActions.RemoveAt(0);
            StartShortActionNoLock(first.Kind, first.DeltaText);
            if (_heldShortActions.Count == 0) return;

            // Preserve the existing two-slot semantics (one playing plus one coalesced pending):
            // any additional intents become part of the pending delta text rather than disappearing.
            string pendingText = _heldShortActions[0].DeltaText ?? "";
            ShortActionKind pendingKind = _heldShortActions[0].Kind;
            for (int i = 1; i < _heldShortActions.Count; i++)
            {
                string more = _heldShortActions[i].DeltaText ?? "";
                if (string.IsNullOrEmpty(more)) continue;
                pendingText = string.IsNullOrEmpty(pendingText) ? more : pendingText + " / " + more;
            }
            if (pendingText.Length > 48) pendingText = pendingText.Substring(0, 48);
            _pendingAction = pendingKind;
            _pendingDeltaText = pendingText;
            _heldShortActions.Clear();
        }

        public bool ShouldShowWindow
        {
            get { lock (_gate) return _previewActive || (_currentAgentId != null && _slots.ContainsKey(_currentAgentId) && IsSlotUsableNoLock(_slots[_currentAgentId])); }
        }

        private static bool IsSlotUsableNoLock(RuntimeSlot s)
        {
            return s != null && s.Enabled && string.IsNullOrEmpty(s.RuntimeDisabledReason);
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
            lock (_gate) { RuntimeSlot s; return _slots.TryGetValue(agentId, out s) && IsSlotUsableNoLock(s); }
        }

        public bool IsAgentUserEnabled(string agentId)
        {
            lock (_gate) { RuntimeSlot s; return _slots.TryGetValue(agentId, out s) && s.Enabled; }
        }

        public string GetAgentRuntimeDisabledReason(string agentId)
        {
            lock (_gate) { RuntimeSlot s; return _slots.TryGetValue(agentId, out s) ? (s.RuntimeDisabledReason ?? "") : ""; }
        }

        public string GetActiveSkinId(string agentId)
        {
            lock (_gate) { RuntimeSlot s; return _slots.TryGetValue(agentId, out s) ? (s.ActiveSkinId ?? "") : ""; }
        }

        public string GetPreferredSkinId(string agentId)
        {
            lock (_gate)
            {
                string id;
                return agentId != null && _settings.Skins.TryGetValue(agentId, out id) ? id : "";
            }
        }

        public void StartupSelect(string preferredAgentId)
        {
            var notices = new List<string>();
            lock (_gate)
            {
                if (_disposed) return;
                string target = null;
                if (!string.IsNullOrEmpty(preferredAgentId) && _slots.ContainsKey(preferredAgentId) && IsSlotUsableNoLock(_slots[preferredAgentId]))
                    target = preferredAgentId;
                if (target == null && !string.IsNullOrEmpty(_settings.LastAgentId) && _slots.ContainsKey(_settings.LastAgentId) && IsSlotUsableNoLock(_slots[_settings.LastAgentId]))
                    target = _settings.LastAgentId;
                if (target == null) foreach (var d in GetEnabledDescriptorsNoLock()) { target = d.Id; break; }
                if (target != null) SwitchToNoLock(target, SelectionSource.Startup);
                else _currentAgentId = null;
                foreach (var s in _slots.Values)
                {
                    if (!string.IsNullOrEmpty(s.LastSkinNotice)) { notices.Add(s.LastSkinNotice); s.LastSkinNotice = ""; }
                }
            }
            BeginRefreshCurrent();
            RaiseStateChanged();
            foreach (string n in notices) RaiseNotice(n);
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
                if (match.Kind == MatchKind.Hit && !string.IsNullOrEmpty(match.AgentId) && _slots.ContainsKey(match.AgentId) && IsSlotUsableNoLock(_slots[match.AgentId]))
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
                if (!BeginRefreshCurrent(false)) RaiseStateChanged();
            }
        }

        public bool SelectManual(string agentId, IntPtr baselineForegroundHwnd)
        {
            RuntimeSlot existingSlot;
            if (!_slots.TryGetValue(agentId, out existingSlot)) return false;
            if (!IsSlotUsableNoLock(existingSlot))
            {
                if (GetAgentRuntimeDisabledReason(agentId).Length > 0) RetryAgentResources(agentId, null);
            }
            bool ok = false;
            lock (_gate)
            {
                RuntimeSlot slot;
                if (_disposed || !_slots.TryGetValue(agentId, out slot) || !IsSlotUsableNoLock(slot)) return false;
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
                if (!BeginRefreshCurrent(false)) RaiseStateChanged();
            }
            return ok;
        }

        private void SwitchToNoLock(string targetId, SelectionSource source)
        {
            RuntimeSlot nextCheck;
            if (!_slots.TryGetValue(targetId, out nextCheck) || !IsSlotUsableNoLock(nextCheck)) return;
            RuntimeSlot prev;
            if (!string.IsNullOrEmpty(_currentAgentId) && _slots.TryGetValue(_currentAgentId, out prev))
            {
                if (prev.ActiveCts != null) { try { prev.ActiveCts.Cancel(); } catch { } }
                prev.RequestSeq++;
                prev.RefreshAgainRequested = false;
                prev.PendingAutoRefresh = false;
                _heldShortActions.Clear();
                var oldProvider = prev.Provider;
                if (oldProvider != null) SuspendProviderAsync(oldProvider);
                NotifyRuntimeDeactivatedNoLock(prev);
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
            NotifyRuntimeActivatedNoLock(next);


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

        private static void NotifyRuntimeDeactivatedNoLock(RuntimeSlot slot)
        {
            if (slot == null || slot.Policy == null) return;
            var aware = slot.Policy as IAgentRuntimeAware;
            if (aware != null) { try { aware.OnAgentDeactivated(); } catch { } }
        }

        private static void NotifyRuntimeActivatedNoLock(RuntimeSlot slot)
        {
            if (slot == null || slot.Policy == null) return;
            var aware = slot.Policy as IAgentRuntimeAware;
            if (aware != null) { try { aware.OnAgentActivated(); } catch { } }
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

        // A started refresh already notifies the UI. A skipped refresh still needs
        // the caller's role-change notification (e.g. switching back mid-request).
        private bool BeginRefreshCurrent(bool forceManual)
        {
            string agentId;
            RuntimeSlot slot;
            CancellationTokenSource cts;
            IQuotaProvider provider;
            long activation;
            int requestId;

            lock (_gate)
            {
                if (_disposed || string.IsNullOrEmpty(_currentAgentId)) return false;
                agentId = _currentAgentId;
                slot = _slots[agentId];
                if (!IsSlotUsableNoLock(slot)) return false;
                if (!_windowVisible) return false;
                if (slot.IsUpdating)
                {
                    if (forceManual) slot.RefreshAgainRequested = true;
                    else
                    {
                        bool activeStillCurrent = slot.ActiveRequestActivation == _activationSeq &&
                            slot.ActiveCts != null && !slot.ActiveCts.IsCancellationRequested;
                        if (!activeStillCurrent) slot.PendingAutoRefresh = true;
                    }
                    return false;
                }
                EnsureProviderNoLock(slot);
                provider = slot.Provider;
                cts = new CancellationTokenSource();
                slot.ActiveCts = cts;
                slot.IsUpdating = true;
                slot.PendingAutoRefresh = false;
                slot.ActiveRequestActivation = _activationSeq;
                requestId = ++slot.RequestSeq;
                slot.PeriodicRefreshSeconds = 30;
                activation = _activationSeq;
            }
            RaiseStateChanged();

            Task.Factory.StartNew(async () =>
            {
                QuotaSnapshot result = null;
                Exception failure = null;
                try { result = await provider.ReadAsync(cts.Token).ConfigureAwait(false); }
                catch (Exception ex) { failure = ex; }

                bool runAgain = false;
                bool runAutoAgain = false;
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
                        slot.ActiveRequestActivation = 0;
                    }

                    if (stillOwner && failure != null && !(failure is OperationCanceledException))
                        result = QuotaSnapshot.Failed(agentId, SnapshotStatus.Unavailable, "provider_exception");

                    if (stillOwner && result != null)
                    {
                        ApplySnapshotNoLock(slot, result);
                        applyChanged = true;
                    }
                    bool currentTarget = _currentAgentId == agentId && !_disposed;
                    if (slot.RefreshAgainRequested && currentTarget)
                    {
                        slot.RefreshAgainRequested = false;
                        runAgain = true;
                    }
                    if (!runAgain && slot.PendingAutoRefresh && currentTarget)
                    {
                        slot.PendingAutoRefresh = false;
                        runAutoAgain = true;
                    }
                }

                try { cts.Dispose(); } catch { }
                if (runAgain) BeginRefreshCurrent(true);
                else if (runAutoAgain) BeginRefreshCurrent(false);
                if (applyChanged) RaiseStateChanged();
            }, CancellationToken.None, TaskCreationOptions.DenyChildAttach, TaskScheduler.Default).Unwrap();
            return true;
        }

        private void ApplySnapshotNoLock(RuntimeSlot slot, QuotaSnapshot result)
        {
            if (result.AgentId != slot.Descriptor.Id) result.AgentId = slot.Descriptor.Id;
            var decision = slot.Policy.Evaluate(slot.LastGoodBaseline, result);
            slot.State = decision.State;
            slot.AttentionKeys = new List<string>(decision.AttentionKeys);
            slot.ExhaustedExplicit = decision.State == SustainedState.Exhausted;
            int retrySeconds = result.RetryAfterSeconds > 0 ? result.RetryAfterSeconds : slot.PeriodicRefreshSeconds;
            slot.NextRefreshUtc = DateTime.UtcNow.AddSeconds(retrySeconds);

            if (result.HasUsableMetrics)
            {
                slot.IsStale = false;
                slot.LastGoodBaseline = QuotaComparer.MergeBaseline(slot.LastGoodBaseline, result);
                slot.LastDisplaySnapshot = result.Clone();
            }
            else if (result.Status != SnapshotStatus.NotLoggedIn && result.Status != SnapshotStatus.AuthInvalid &&
                     result.Status != SnapshotStatus.IdentityUnconfirmed &&
                     slot.LastGoodBaseline != null && slot.LastGoodBaseline.HasUsableMetrics)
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
            if (slot.State == SustainedState.Offline) _heldShortActions.Clear();

            if (decision.HasConsumption && slot.State != SustainedState.Offline)
            {
                string deltaText = FormatDeltas(decision.Deltas);
                if (_shortActionHold)
                {
                    AddHeldShortActionNoLock(ShortActionKind.Consume, deltaText);
                }
                else if (_shortAction != ShortActionKind.None)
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
            StartShortActionNoLock(ShortActionKind.Consume, deltaText);
        }

        private void StartShortActionNoLock(ShortActionKind kind, string deltaText)
        {
            _shortAction = kind;
            _shortStartedUtc = DateTime.UtcNow;
            _shortDeltaText = deltaText ?? "";
            RuntimeSlot s = _slots[_currentAgentId];
            EnsureViewNoLock(s);
            int fallback = kind == ShortActionKind.Enter ? 700 : 850;
            _shortDurationMs = s.View is IActionTiming ? ((IActionTiming)s.View).GetActionDurationMs(kind) : fallback;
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
                    if (!_shortActionHold && _shortAction != ShortActionKind.None && (now - _shortStartedUtc).TotalMilliseconds >= _shortDurationMs)
                    {
                        if (_pendingAction.HasValue)
                        {
                            ShortActionKind nextKind = _pendingAction.Value;
                            _pendingAction = null;
                            string nextText = _pendingDeltaText;
                            _pendingDeltaText = "";
                            StartShortActionNoLock(nextKind, nextText);
                            _shortStartedUtc = now;
                        }
                        else
                        {
                            _shortAction = ShortActionKind.None;
                            _shortDeltaText = "";
                        }
                        changed = true;
                    }

                    if (AutoRefreshEnabled && _windowVisible && !string.IsNullOrEmpty(_currentAgentId) && _previewActive == false)
                    {
                        var cur = _slots[_currentAgentId];
                        if (IsSlotUsableNoLock(cur) && !cur.IsUpdating && cur.NextRefreshUtc <= now) refreshTarget = _currentAgentId;
                    }
                }
            }

            if (refreshTarget != null) BeginRefreshCurrent(false);
            if (changed) RaiseStateChanged();
        }

        public bool WindowVisible { get { lock (_gate) return _windowVisible; } }

        /// <summary>Set by the application shell; hidden windows must not issue new provider reads.</summary>
        public void SetWindowVisible(bool visible)
        {
            bool showRefresh = false;
            lock (_gate)
            {
                if (_disposed || _windowVisible == visible) return;
                _windowVisible = visible;
                RuntimeSlot cur = null;
                if (!string.IsNullOrEmpty(_currentAgentId)) _slots.TryGetValue(_currentAgentId, out cur);
                if (!visible)
                {
                    if (cur != null)
                    {
                        if (cur.ActiveCts != null) { try { cur.ActiveCts.Cancel(); } catch { } }
                        if (cur.Policy is IAgentRuntimeAware)
                        {
                            try { ((IAgentRuntimeAware)cur.Policy).OnWindowHidden(); } catch { }
                        }
                    }
                }
                else
                {
                    showRefresh = !_previewActive && cur != null && IsSlotUsableNoLock(cur);
                }
            }
            if (showRefresh) BeginRefreshCurrent(false);
        }

        public void EnableAgent(string agentId, bool enabled, WindowFacts currentForeground)
        {
            bool needSelect = false;
            ICharacterView viewToDispose = null;
            RuntimeSlot slot;
            lock (_gate)
            {
                if (_disposed || !_slots.TryGetValue(agentId, out slot)) return;
            }

            if (enabled)
            {
                bool runtimeWasDisabled = GetAgentRuntimeDisabledReason(agentId).Length > 0;
                if (runtimeWasDisabled || (slot.ActiveSkin == null && slot.Module is ISkinModule))
                {
                    RetrySlotSkinInternal(agentId, false);
                    lock (_gate)
                    {
                        if (_disposed || !_slots.TryGetValue(agentId, out slot)) return;
                        if (!string.IsNullOrEmpty(slot.RuntimeDisabledReason))
                        {
                            slot.Enabled = true;
                            _settings.Enabled[agentId] = true;
                            if (_settingsStore != null) _settingsStore.Save(_settings);
                        }
                    }
                    if (GetAgentRuntimeDisabledReason(agentId).Length > 0)
                    {
                        RaiseStateChanged();
                        RaiseNotice(slot.Descriptor.DisplayName + " 皮肤资源仍不可用，保持临时停用");
                        return;
                    }
                }
            }

            lock (_gate)
            {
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
                    slot.PendingAutoRefresh = false;
                    slot.RefreshAgainRequested = false;
                    if (slot.Provider != null) SuspendProviderAsync(slot.Provider);
                    if (slot.View != null) { viewToDispose = slot.View; slot.View = null; }
                    _shortAction = ShortActionKind.None;
                    _pendingAction = null;
                    _heldShortActions.Clear();

                    if (_currentAgentId == agentId)
                    {
                        _activationSeq++;
                        _currentAgentId = null;
                        NotifyRuntimeDeactivatedNoLock(slot);
                        needSelect = true;
                    }
                }
                else if (_currentAgentId == null || !_slots.ContainsKey(_currentAgentId) || !IsSlotUsableNoLock(_slots[_currentAgentId]))
                {
                    needSelect = true;
                }
            }

            if (viewToDispose != null) DisposeViewSerialized(viewToDispose);

            if (needSelect)
            {
                string chosen = ResolveFallbackAfterEnableChange(currentForeground);
                lock (_gate)
                {
                    if (chosen != null) SwitchToNoLock(chosen, SelectionSource.Auto);
                }
                if (chosen != null) BeginRefreshCurrent();
            }
            RaiseStateChanged();
        }

        public bool RetryAgentResources(string agentId, WindowFacts currentForeground)
        {
            EnableAgent(agentId, true, currentForeground);
            return IsAgentEnabled(agentId);
        }

        private string ResolveFallbackAfterEnableChange(WindowFacts currentForeground)
        {
            lock (_gate)
            {
                if (currentForeground != null)
                {
                    var m = _matcher.Match(currentForeground, GetEnabledDescriptorsNoLock());
                    if (m.Kind == MatchKind.Hit && !string.IsNullOrEmpty(m.AgentId) && _slots.ContainsKey(m.AgentId) && IsSlotUsableNoLock(_slots[m.AgentId])) return m.AgentId;
                }
                if (!string.IsNullOrEmpty(_lastActiveEnabledId) && _slots.ContainsKey(_lastActiveEnabledId) && IsSlotUsableNoLock(_slots[_lastActiveEnabledId])) return _lastActiveEnabledId;
                if (!string.IsNullOrEmpty(_settings.LastAgentId) && _slots.ContainsKey(_settings.LastAgentId) && IsSlotUsableNoLock(_slots[_settings.LastAgentId])) return _settings.LastAgentId;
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
                _sizePreviewPx = null;
                _settings.SizePx = px;
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
            RaiseStateChanged();
        }

        public void SetSizePreview(int? px)
        {
            lock (_gate)
            {
                if (px.HasValue)
                {
                    int v = px.Value;
                    if (v < 240) v = 240;
                    if (v > 1400) v = 1400;
                    _sizePreviewPx = v;
                }
                else _sizePreviewPx = null;
            }
            RaiseStateChanged();
        }

        public int GetMaxAllowedSizePx(Rectangle workArea)
        {
            lock (_gate)
            {
                string dockMode = _settings.DockMode;
                string alignMode = _settings.DockAlignMode;
                int pref = _sizePreviewPx ?? _settings.SizePx;
                return ComputeMaxAllowedSizeNoLock(workArea, dockMode, alignMode, pref);
            }
        }

        public int GetCurrentWindowHeightForBase(int basePx)
        {
            lock (_gate)
            {
                RuntimeSlot s = !string.IsNullOrEmpty(_currentAgentId) && _slots.ContainsKey(_currentAgentId) ? _slots[_currentAgentId] : null;
                SkinDescriptor skin = s != null ? s.ActiveSkin : null;
                if (skin == null)
                    skin = new SkinDescriptor { CanvasWidth = 1717, CanvasHeight = 1373, BodyTopY = 145, BodyBottomY = 1370, BodyCenterX = 865, UseBodyHeightScale = true, ActionMarginX = 14, Renderer = "codex-handheld" };
                bool mirror = s != null ? CurrentMirrorNoLock(s, _settings.DockMode) : false;
                return SkinGeometry.ComputeSize(skin, basePx, mirror).WindowHeight;
            }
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

        public void SetDockAlignMode(string mode)
        {
            if (mode != "center" && mode != "edge") return;
            lock (_gate)
            {
                if (_settings.DockAlignMode == mode) return;
                _settings.DockAlignMode = mode;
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
                RuntimeSlot s = !string.IsNullOrEmpty(_currentAgentId) && _slots.ContainsKey(_currentAgentId) ? _slots[_currentAgentId] : null;
                if (s != null && s.ActiveSkin != null)
                {
                    var sz = SkinGeometry.ComputeSize(s.ActiveSkin, _settings.SizePx, CurrentMirrorNoLock(s, _settings.DockMode));
                    sz.BodyBottomY = ResolveVisibleBodyBottomY(s.ActiveSkin, s.View);
                    _settings.FreeBodyCenterX = (int)Math.Round(x + sz.CenterOffsetInWindowPx);
                    _settings.FreeBodyBottomY = (int)Math.Round(y + sz.BodyBottomOffsetInWindowPx);
                }
                else
                {
                    _settings.FreeBodyCenterX = null;
                    _settings.FreeBodyBottomY = null;
                }
                if (_settingsStore != null) _settingsStore.Save(_settings);
            }
        }

        public int? FreeBodyCenterX { get { lock (_gate) return _settings.FreeBodyCenterX; } }
        public int? FreeBodyBottomY { get { lock (_gate) return _settings.FreeBodyBottomY; } }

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

        public IList<PreviewMenuItem> GetPreviewMenuItems()
        {
            lock (_gate)
            {
                string target = ResolvePreviewTargetNoLock();
                RuntimeSlot s;
                if (target != null && _slots.TryGetValue(target, out s) && s.Module is IQuotaPreviewProvider)
                {
                    try
                    {
                        IList<PreviewMenuItem> items = ((IQuotaPreviewProvider)s.Module).GetPreviewItems();
                        if (items != null && items.Count > 0) return new List<PreviewMenuItem>(items);
                    }
                    catch { }
                }
                return BuildLegacyPreviewMenu();
            }
        }

        private string ResolvePreviewTargetNoLock()
        {
            string target = !string.IsNullOrEmpty(_currentAgentId) ? _currentAgentId : null;
            if (target == null) foreach (var d in GetEnabledDescriptorsNoLock()) { target = d.Id; break; }
            if (target == null) foreach (var m in _modules) { target = m.Describe().Id; break; }
            return target;
        }

        private static List<PreviewMenuItem> BuildLegacyPreviewMenu()
        {
            var items = new List<PreviewMenuItem>();
            items.Add(new PreviewMenuItem { Label = "预览：常态（停留）", ScenarioId = "normal" });
            items.Add(new PreviewMenuItem { Label = "预览：见底（停留，周剩余57%/5h已用98%）", ScenarioId = "low" });
            items.Add(new PreviewMenuItem { Label = "预览：耗尽（停留）", ScenarioId = "exhausted" });
            items.Add(new PreviewMenuItem { Label = "预览：离线（停留）", ScenarioId = "offline" });
            items.Add(new PreviewMenuItem { Label = "预览：入场定格", ScenarioId = "enter_freeze" });
            items.Add(new PreviewMenuItem { Label = "播放一次：入场", ScenarioId = "enter_play" });
            items.Add(new PreviewMenuItem { Label = "预览：消耗定格（数字先更新）", ScenarioId = "consume_freeze" });
            items.Add(new PreviewMenuItem { Label = "播放一次：消耗", ScenarioId = "consume_play" });
            items.Add(new PreviewMenuItem { Label = "场景：入场时已见底", ScenarioId = "enter_low", SeparatorBefore = true });
            items.Add(new PreviewMenuItem { Label = "场景：连续消耗后耗尽", ScenarioId = "consume_to_exhausted" });
            items.Add(new PreviewMenuItem { Label = "场景：离线后恢复", ScenarioId = "offline_recover" });
            items.Add(new PreviewMenuItem { Label = "场景：动作打断与收敛（模拟）", ScenarioId = "switch_interrupt" });
            items.Add(new PreviewMenuItem { Label = "对照：Kimi 额外钱包面板", ScenarioId = "wallet" });
            items.Add(new PreviewMenuItem { Label = "对照：部分读数缺失", ScenarioId = "partial_missing" });
            return items;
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
                _previewSnapshot = null;
                _previewExhausted = false;
                _previewAttention = new List<string>();

                var modulePreview = _slots[target].Module as IQuotaPreviewProvider;
                if (modulePreview != null)
                {
                    QuotaPreviewScenario sc = null;
                    try { sc = modulePreview.CreatePreview(scenarioId); } catch { sc = null; }
                    if (sc == null || sc.Snapshot == null)
                    {
                        _previewActive = false;
                        _previewSnapshot = null;
                        _previewSteps = new List<PreviewStep>();
                        _previewAction = ShortActionKind.None;
                    }
                    else
                    {
                        _previewSnapshot = sc.Snapshot.Clone();
                        _previewSnapshot.AgentId = target;
                        _previewState = sc.State;
                        _previewAction = sc.Action;
                        _previewFreeze = sc.Freeze;
                        _previewFreezeProgress = sc.FreezeProgress;
                        _previewDeltaText = sc.DeltaText ?? "";
                        _previewStale = sc.Stale;
                        _previewExhausted = sc.State == SustainedState.Exhausted;
                        _previewAttention = new List<string>();
                    }
                }
                else
                {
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
            lock (_viewSync)
            {
                ICharacterView view = null;
                CharacterFrame frame = null;
                lock (_gate)
                {
                    if (_disposed) return;
                    string id = _previewActive ? _previewAgentId : _currentAgentId;
                    RuntimeSlot s;
                    if (string.IsNullOrEmpty(id) || !_slots.TryGetValue(id, out s)) return;
                    if (!_previewActive && !IsSlotUsableNoLock(s)) return;
                    EnsureViewNoLock(s);
                    view = s.View;
                    frame = view != null ? BuildFrameNoLock(s, id) : null;
                }
                if (view != null && frame != null) view.Draw(surface, frame);
            }
        }

        public CharacterFrame GetFrameSnapshot()
        {
            lock (_viewSync)
            {
                lock (_gate)
                {
                    string id = _previewActive ? _previewAgentId : _currentAgentId;
                    if (string.IsNullOrEmpty(id)) return null;
                    RuntimeSlot s = _slots[id];
                    if (!_previewActive && !IsSlotUsableNoLock(s)) return null;
                    EnsureViewNoLock(s);
                    if (s.View == null && !_previewActive) return null;
                    return BuildFrameNoLock(s, id);
                }
            }
        }

        /// <summary>Module-owned tray/menu summary; null when the current module uses the legacy percentage path.</summary>
        public string GetAgentUiSummary(CharacterFrame frame)
        {
            if (frame == null || string.IsNullOrEmpty(frame.AgentId)) return null;
            IAgentModule module = null;
            lock (_gate)
            {
                RuntimeSlot s;
                if (_slots.TryGetValue(frame.AgentId, out s)) module = s.Module;
            }
            IAgentUiTextProvider p = module as IAgentUiTextProvider;
            if (p == null) return null;
            try { return p.BuildSummary(frame); } catch { return null; }
        }

        public string GetAgentUiHoverText()
        {
            CharacterFrame frame = GetFrameSnapshot();
            return GetAgentUiSummaryText(frame, true);
        }

        private string GetAgentUiSummaryText(CharacterFrame frame, bool hover)
        {
            if (frame == null || string.IsNullOrEmpty(frame.AgentId)) return "";
            IAgentModule module = null;
            lock (_gate)
            {
                RuntimeSlot s;
                if (_slots.TryGetValue(frame.AgentId, out s)) module = s.Module;
            }
            IAgentUiTextProvider p = module as IAgentUiTextProvider;
            if (p == null) return "";
            try { return hover ? (p.BuildHoverText(frame) ?? "") : (p.BuildSummary(frame) ?? ""); }
            catch { return ""; }
        }

        private CharacterFrame BuildFrameNoLock(RuntimeSlot s, string id)
        {
            bool mirror = s.View != null && s.View is IMirrorPolicy ? ((IMirrorPolicy)s.View).ResolveMirror(_settings.DockMode, _settings.Flip) : _settings.Flip;
            int cw = 1200, ch = 1024;
            var layoutHolder = s.View as ICanvasLayoutInfo;
            if (layoutHolder != null) { cw = layoutHolder.LayoutCanvasWidth; ch = layoutHolder.LayoutCanvasHeight; }
            SkinDescriptor skin = s.ActiveSkin;

            var frame = new CharacterFrame
            {
                AgentId = id,
                SkinId = s.ActiveSkinId ?? "default",
                BodyCenterX = skin != null ? skin.BodyCenterX : cw / 2f,
                BodyTopY = skin != null ? skin.BodyTopY : 0f,
                BodyBottomY = skin != null ? ResolveVisibleBodyBottomY(skin, s.View) : ch,
                UseBodyHeightScale = skin != null && skin.UseBodyHeightScale,
                ActionMarginX = skin != null ? skin.ActionMarginX : 0f,
                Mirror = mirror,
                CanvasWidth = cw,
                CanvasHeight = ch,
                AttentionKeys = new List<string>()
            };

            if (_previewActive)
            {
                float progress = _previewFreeze ? _previewFreezeProgress : 0f;
                if (!_previewFreeze && _previewAction != ShortActionKind.None)
                {
                    double dur = 800;
                    if (s.View is IActionTiming) dur = ((IActionTiming)s.View).GetActionDurationMs(_previewAction);
                    progress = (float)Math.Min(1.0, (DateTime.UtcNow - _previewActionStartedUtc).TotalMilliseconds / dur);
                }
                frame.Snapshot = _previewSnapshot.Clone();
                frame.State = _previewState;
                frame.ShortAction = _previewAction;
                frame.ActionProgress = progress;
                frame.ActionDeltaText = _previewDeltaText;
                frame.IsUpdating = false;
                frame.IsStale = _previewStale;
                frame.IsExhaustedExplicit = _previewExhausted;
                frame.IsTestMode = true;
                frame.AttentionKeys = new List<string>(_previewAttention);
                frame.PreviewFreeze = _previewFreeze;
                return frame;
            }

            float p = 0;
            if (_shortAction != ShortActionKind.None)
                p = (float)Math.Min(1.0, Math.Max(0.0, (DateTime.UtcNow - _shortStartedUtc).TotalMilliseconds / Math.Max(1, _shortDurationMs)));

            frame.Snapshot = (s.LastDisplaySnapshot ?? new QuotaSnapshot { AgentId = id }).Clone();
            frame.State = s.State;
            frame.ShortAction = _shortAction;
            frame.ActionProgress = p;
            frame.ActionDeltaText = _shortDeltaText;
            frame.IsUpdating = s.IsUpdating;
            frame.IsStale = s.IsStale;
            frame.IsExhaustedExplicit = s.ExhaustedExplicit;
            frame.IsTestMode = false;
            frame.AttentionKeys = new List<string>(s.AttentionKeys);
            return frame;
        }

        private void EnsureProviderNoLock(RuntimeSlot s)
        {
            if (s.Provider == null) s.Provider = s.Module.CreateProvider();
        }

        private void EnsureViewNoLock(RuntimeSlot s)
        {
            if (s.View != null) return;
            if (!string.IsNullOrEmpty(s.RuntimeDisabledReason)) return;
            if (s.ActiveSkin != null && s.Module is ISkinModule)
            {
                try { s.View = ((ISkinModule)s.Module).CreateView(_assets, s.ActiveSkin); }
                catch (Exception ex) { s.View = null; s.RuntimeDisabledReason = "skin_view_create_failed"; s.RuntimeDisabledMessage = ex.GetType().Name; }
                return;
            }
            s.View = s.Module.CreateView(_assets);
        }

        // ---------------- Multi-skin management ----------------

        private void InitializeSkinForSlotNoLock(RuntimeSlot slot, SettingsLoadStatus loadStatus)
        {
            if (!(slot.Module is ISkinModule))
            {
                slot.ActiveSkinId = slot.Descriptor.DefaultSkin ?? "default";
                slot.ActiveSkin = null;
                return;
            }

            string agentId = slot.Descriptor.Id;
            var skins = _skinCatalog.GetSkins(_assets, slot.Module, true);
            string preferred;
            if (!_settings.Skins.TryGetValue(agentId, out preferred) || string.IsNullOrEmpty(preferred))
            {
                bool hasV2 = false;
                foreach (var sk in skins) if (sk.SkinId == "v2") { hasV2 = true; break; }
                preferred = hasV2 ? "v2" : (slot.Descriptor.DefaultSkin ?? "default");
                _settings.Skins[agentId] = preferred;
            }

            string failReason;
            ICharacterView view;
            SkinDescriptor chosen = ChooseSkinCandidateNoLock(slot, skins, preferred, out view, out failReason);
            if (chosen != null)
            {
                slot.ActiveSkin = chosen;
                slot.ActiveSkinId = chosen.SkinId;
                slot.View = view;
                slot.RuntimeDisabledReason = "";
                slot.RuntimeDisabledMessage = "";
                if (!string.Equals(chosen.SkinId, preferred, StringComparison.Ordinal))
                    slot.LastSkinNotice = slot.Descriptor.DisplayName + " 原皮肤不可用，暂用 " + chosen.DisplayName;
            }
            else
            {
                slot.ActiveSkin = null;
                slot.ActiveSkinId = "";
                slot.View = null;
                slot.RuntimeDisabledReason = "skin_unavailable";
                slot.RuntimeDisabledMessage = string.IsNullOrEmpty(failReason) ? "所有皮肤资源不可用" : failReason;
                slot.LastSkinNotice = slot.Descriptor.DisplayName + " 所有皮肤不可用，已临时停用：" + slot.RuntimeDisabledMessage;
            }
        }

        private SkinDescriptor ChooseSkinCandidateNoLock(RuntimeSlot slot, List<SkinDescriptor> skins, string preferredSkinId,
            out ICharacterView createdView, out string failReason)
        {
            createdView = null;
            var order = new List<string>();
            if (!string.IsNullOrEmpty(preferredSkinId)) order.Add(preferredSkinId);
            if (!order.Contains("default")) order.Add("default");
            foreach (var s in skins) if (!order.Contains(s.SkinId)) order.Add(s.SkinId);

            var reasons = new List<string>();
            foreach (string id in order)
            {
                SkinDescriptor desc = null;
                foreach (var s in skins) if (s.SkinId == id) { desc = s; break; }
                if (desc == null) { reasons.Add(id + ":not_found"); continue; }
                if (!desc.IsAvailable) { reasons.Add(id + ":" + desc.UnavailableReason); continue; }

                ICharacterView candidate = null;
                string why;
                if (TryCreatePreflightView(slot, desc, out candidate, out why))
                {
                    createdView = candidate;
                    failReason = "";
                    return desc.Clone();
                }
                reasons.Add(id + ":" + why);
                _skinCatalog.MarkUnavailable(slot.Descriptor.Id, id, why);
            }
            failReason = string.Join("; ", new List<string>(reasons).ToArray());
            if (failReason.Length > 220) failReason = failReason.Substring(0, 220);
            return null;
        }

        private bool TryCreatePreflightView(RuntimeSlot slot, SkinDescriptor desc, out ICharacterView candidate, out string reason)
        {
            candidate = null;
            reason = "";
            try
            {
                candidate = ((ISkinModule)slot.Module).CreateView(_assets, desc);
                if (candidate == null) { reason = "null_view"; return false; }
                bool mirror = candidate is IMirrorPolicy ? ((IMirrorPolicy)candidate).ResolveMirror(_settings.DockMode, _settings.Flip) : _settings.Flip;
                var sample = MakeSampleSnapshot(slot.Descriptor.Id);
                var f = new CharacterFrame
                {
                    AgentId = slot.Descriptor.Id,
                    SkinId = desc.SkinId,
                    Snapshot = sample,
                    State = SustainedState.Normal,
                    ShortAction = ShortActionKind.None,
                    ActionProgress = 0f,
                    IsTestMode = false,
                    Mirror = mirror,
                    CanvasWidth = candidate is ICanvasLayoutInfo ? ((ICanvasLayoutInfo)candidate).LayoutCanvasWidth : desc.CanvasWidth,
                    CanvasHeight = candidate is ICanvasLayoutInfo ? ((ICanvasLayoutInfo)candidate).LayoutCanvasHeight : desc.CanvasHeight,
                    BodyCenterX = desc.BodyCenterX,
                    BodyTopY = desc.BodyTopY,
                    BodyBottomY = desc.BodyBottomY,
                    AttentionKeys = new List<string>()
                };
                var sz = SkinGeometry.ComputeSize(desc, 340, mirror);
                using (var bmp = new Bitmap(sz.WindowWidth, sz.WindowHeight, PixelFormat.Format32bppArgb))
                using (var ds = new DrawSurface(bmp))
                {
                    ds.Clear();
                    candidate.Draw(ds, f);
                }
                if (candidate is ISkinViewValidation && !((ISkinViewValidation)candidate).HasUsableSkinFrame)
                {
                    reason = "skin_frame_unusable_or_placeholder";
                    candidate.Dispose();
                    candidate = null;
                    return false;
                }
                if (candidate is IResourceReleasable) ((IResourceReleasable)candidate).ReleaseHeavyResources();
                return true;
            }
            catch (Exception ex)
            {
                reason = "preflight_exception:" + ex.GetType().Name;
                if (candidate != null) { try { candidate.Dispose(); } catch { } candidate = null; }
                return false;
            }
        }

        private static QuotaSnapshot MakeSampleSnapshot(string agentId)
        {
            return new QuotaSnapshot
            {
                AgentId = agentId,
                ScopeKey = "skin-preflight",
                ModeKey = "preflight",
                ObservedAtUtc = DateTime.UtcNow,
                Status = SnapshotStatus.Ok,
                Metrics = new List<MetricValue>
                {
                    new MetricValue { Key = "long_used", Label = agentId == "kimi" ? "月已用" : "周已用", Unit = "%", Value = 43, ValueKind = "used", PeriodMinutes = 10080, Status = MetricStatus.Ok },
                    new MetricValue { Key = "long_remaining", Label = agentId == "kimi" ? "月剩余" : "周剩余", Unit = "%", Value = 57, ValueKind = "remaining", PeriodMinutes = 10080, Status = MetricStatus.Ok },
                    new MetricValue { Key = "short_used", Label = "5h已用", Unit = "%", Value = 31, ValueKind = "used", PeriodMinutes = 300, Status = MetricStatus.Ok }
                }
            };
        }

        public List<SkinMenuItemInfo> GetSkinMenuItems(string agentId, bool rescan)
        {
            var result = new List<SkinMenuItemInfo>();
            lock (_gate)
            {
                RuntimeSlot slot;
                if (!_slots.TryGetValue(agentId, out slot)) return result;
                var skins = _skinCatalog.GetSkins(_assets, slot.Module, rescan);
                string pref = GetPreferredSkinIdNoLock(agentId);
                string active = slot.ActiveSkinId ?? "";
                foreach (var sk in skins)
                {
                    result.Add(new SkinMenuItemInfo
                    {
                        SkinId = sk.SkinId,
                        DisplayName = sk.DisplayName,
                        IsActive = sk.SkinId == active,
                        IsPreferred = sk.SkinId == pref,
                        IsAvailable = sk.IsAvailable,
                        Reason = sk.UnavailableReason ?? ""
                    });
                }
            }
            return result;
        }

        private string GetPreferredSkinIdNoLock(string agentId)
        {
            string v;
            return _settings.Skins != null && _settings.Skins.TryGetValue(agentId, out v) ? (v ?? "") : "";
        }

        private bool SaveSettingsNoLock()
        {
            if (_settingsStore == null) return true;
            return _settingsStore.Save(_settings);
        }

        public bool SelectSkin(string agentId, string skinId)
        {
            if (string.IsNullOrEmpty(agentId) || !SkinCatalog.IsSafeSkinId(skinId)) return false;
            RuntimeSlot slot;
            lock (_gate)
            {
                if (_disposed || !_slots.TryGetValue(agentId, out slot)) return false;
                if (_previewActive)
                {
                    RaiseNotice("演出预览期间不能换肤");
                    return false;
                }
            }

            if (!(slot.Module is ISkinModule))
            {
                string defId = slot.Descriptor.DefaultSkin ?? "default";
                return string.Equals(skinId, defId, StringComparison.Ordinal);
            }
            var skins = _skinCatalog.GetSkins(_assets, slot.Module, true);
            string activeId;
            string prefId;
            lock (_gate)
            {
                activeId = slot.ActiveSkinId ?? "";
                prefId = GetPreferredSkinIdNoLock(agentId);
                if (_previewActive)
                {
                    RaiseNotice("演出预览期间不能换肤");
                    return false;
                }
            }

            if (string.Equals(skinId, activeId, StringComparison.Ordinal))
            {
                if (string.Equals(prefId, skinId, StringComparison.Ordinal)) return true;
                bool savedNow;
                lock (_gate)
                {
                    _settings.Skins[agentId] = skinId;
                    savedNow = SaveSettingsNoLock();
                }
                if (!savedNow) RaiseNotice("已确认当前皮肤，但设置保存失败，重启后可能不保留");
                RaiseStateChanged();
                return savedNow;
            }

            SkinDescriptor desc = null;
            foreach (var s in skins) if (s.SkinId == skinId) { desc = s; break; }
            if (desc == null || !desc.IsAvailable)
            {
                string why = desc != null && !string.IsNullOrEmpty(desc.UnavailableReason) ? desc.UnavailableReason : "not_found";
                RaiseNotice("目标皮肤不可用，已保持原皮肤：" + why);
                return false;
            }

            ICharacterView candidate;
            string failWhy;
            if (!TryCreatePreflightView(slot, desc, out candidate, out failWhy))
            {
                _skinCatalog.MarkUnavailable(agentId, skinId, failWhy);
                RaiseNotice("皮肤 " + desc.DisplayName + " 加载失败，已保持原皮肤（" + failWhy + "）");
                return false;
            }

            ICharacterView oldView = null;
            bool committed = false;
            bool saved = false;
            lock (_viewSync)
            {
                lock (_gate)
                {
                    RuntimeSlot cur;
                    if (!_disposed && !_previewActive && _slots.TryGetValue(agentId, out cur) && object.ReferenceEquals(cur, slot)
                        && string.Equals(slot.ActiveSkinId ?? "", activeId, StringComparison.Ordinal))
                    {
                        oldView = slot.View;
                        slot.View = candidate;
                        slot.ActiveSkin = desc.Clone();
                        slot.ActiveSkinId = desc.SkinId;
                        slot.RuntimeDisabledReason = "";
                        slot.RuntimeDisabledMessage = "";
                        _settings.Skins[agentId] = skinId;
                        if (_currentAgentId == agentId)
                        {
                            _shortAction = ShortActionKind.None;
                            _pendingAction = null;
                            _heldShortActions.Clear();
                            _shortDeltaText = "";
                            _pendingDeltaText = "";
                        }
                        saved = SaveSettingsNoLock();
                        committed = true;
                    }
                }
                if (oldView != null && !object.ReferenceEquals(oldView, candidate)) DisposeViewDirect(oldView);
            }

            if (!committed)
            {
                DisposeViewDirect(candidate);
                return false;
            }
            if (!saved) RaiseNotice("皮肤已切换，但选择记录保存失败，重启后可能不保留");
            RaiseStateChanged();
            return saved;
        }

        private bool RetrySlotSkinInternal(string agentId, bool updatePreference)
        {
            RuntimeSlot slot;
            lock (_gate)
            {
                if (_disposed || !_slots.TryGetValue(agentId, out slot) || !(slot.Module is ISkinModule)) return false;
            }
            var skins = _skinCatalog.GetSkins(_assets, slot.Module, true);
            string preferred;
            lock (_gate) { preferred = GetPreferredSkinIdNoLock(agentId); }

            ICharacterView candidate;
            string failReason;
            SkinDescriptor chosen = ChooseSkinCandidateNoLock(slot, skins, preferred, out candidate, out failReason);
            if (chosen == null)
            {
                lock (_gate)
                {
                    slot.RuntimeDisabledReason = "skin_unavailable";
                    slot.RuntimeDisabledMessage = failReason;
                }
                return false;
            }

            ICharacterView oldView = null;
            bool ok = false;
            lock (_viewSync)
            {
                lock (_gate)
                {
                    if (!_disposed && _slots.ContainsKey(agentId))
                    {
                        oldView = slot.View;
                        slot.View = candidate;
                        slot.ActiveSkin = chosen;
                        slot.ActiveSkinId = chosen.SkinId;
                        slot.RuntimeDisabledReason = "";
                        slot.RuntimeDisabledMessage = "";
                        if (updatePreference) _settings.Skins[agentId] = chosen.SkinId;
                        if (_currentAgentId == agentId) { _shortAction = ShortActionKind.None; _pendingAction = null; _heldShortActions.Clear(); }
                        ok = true;
                    }
                }
                if (oldView != null && !object.ReferenceEquals(oldView, candidate)) DisposeViewDirect(oldView);
            }
            if (!ok) DisposeViewDirect(candidate);
            return ok;
        }

        private bool CurrentMirrorNoLock(RuntimeSlot s, string dockMode)
        {
            if (s.View != null && s.View is IMirrorPolicy) return ((IMirrorPolicy)s.View).ResolveMirror(dockMode, _settings.Flip);
            string renderer = s.ActiveSkin != null ? s.ActiveSkin.Renderer : "";
            return SkinGeometry.ResolveMirrorForRenderer(renderer, dockMode, _settings.Flip);
        }

        public Rectangle GetWindowLayout(string dockModeOverride, Rectangle workArea)
        {
            lock (_gate)
            {
                string dockMode = dockModeOverride ?? _settings.DockMode;
                string alignMode = _settings.DockAlignMode;
                RuntimeSlot s = null;
                string id = _previewActive ? _previewAgentId : _currentAgentId;
                if (!string.IsNullOrEmpty(id) && _slots.TryGetValue(id, out s))
                {
                    if (!_previewActive && !IsSlotUsableNoLock(s)) s = null;
                }
                SkinDescriptor activeSkin = GetActiveSkinOrFallbackNoLock(s);
                bool mirror = s != null ? CurrentMirrorNoLock(s, dockMode) : SkinGeometry.ResolveMirrorForRenderer(activeSkin.Renderer, dockMode, _settings.Flip);
                int prefSize = _sizePreviewPx ?? _settings.SizePx;
                int maxAllowed = ComputeMaxAllowedSizeNoLock(workArea, dockMode, alignMode, prefSize);
                int effectiveSize = prefSize > maxAllowed ? maxAllowed : prefSize;
                return ComputeWindowRectNoLock(s, activeSkin, dockMode, alignMode, effectiveSize, workArea, mirror);
            }
        }

        private SkinDescriptor GetActiveSkinOrFallbackNoLock(RuntimeSlot s)
        {
            if (s != null && s.ActiveSkin != null) return s.ActiveSkin;
            return new SkinDescriptor
            {
                AgentId = s != null ? s.Descriptor.Id : "codex",
                SkinId = "default",
                CanvasWidth = 1717,
                CanvasHeight = 1373,
                BodyCenterX = 858.5f,
                BodyTopY = 0f,
                BodyBottomY = 1373f,
                Renderer = "codex-handheld"
            };
        }

        private void ComputeCommonExtentsNoLock(SkinDescriptor activeSkin, int baseSizePx, string dockMode, out double maxLeft, out double maxRight)
        {
            double ml = 0, mr = 0;
            bool any = false;
            foreach (var slot in _slots.Values)
            {
                if (!IsSlotUsableNoLock(slot) || !(slot.Module is ISkinModule)) continue;
                foreach (var sk in _skinCatalog.GetSkins(_assets, slot.Module, false))
                {
                    if (!sk.IsAvailable) continue;
                    bool m = SkinGeometry.ResolveMirrorForRenderer(sk.Renderer, dockMode, _settings.Flip);
                    var other = SkinGeometry.ComputeSize(sk, baseSizePx, m);
                    ml = Math.Max(ml, other.LeftOuterExtentPx(8));
                    mr = Math.Max(mr, other.RightOuterExtentPx(8));
                    any = true;
                }
            }
            if (!any)
            {
                var cur = SkinGeometry.ComputeSize(activeSkin, baseSizePx, SkinGeometry.ResolveMirrorForRenderer(activeSkin.Renderer, dockMode, _settings.Flip));
                ml = cur.LeftOuterExtentPx(8);
                mr = cur.RightOuterExtentPx(8);
            }
            maxLeft = ml;
            maxRight = mr;
        }

        private static float ResolveVisibleBodyBottomY(SkinDescriptor skin, ICharacterView view)
        {
            if (view is IBodyBottomAnchorPolicy) return ((IBodyBottomAnchorPolicy)view).GetVisibleBottomAnchorY();
            return skin != null ? skin.BodyBottomY : 1373f;
        }

        private Rectangle ComputeWindowRectNoLock(RuntimeSlot slot, SkinDescriptor activeSkin, string dockMode, string alignMode, int baseSizePx, Rectangle workArea, bool mirror)
        {
            var cur = SkinGeometry.ComputeSize(activeSkin, baseSizePx, mirror);
            cur.BodyBottomY = ResolveVisibleBodyBottomY(activeSkin, slot != null ? slot.View : null);
            double maxLeft, maxRight;
            ComputeCommonExtentsNoLock(activeSkin, baseSizePx, dockMode, out maxLeft, out maxRight);

            int? expX = _settings.FreeBodyCenterX;
            int? expY = _settings.FreeBodyBottomY;
            if ((!expX.HasValue || !expY.HasValue) && _settings.FreeX.HasValue && _settings.FreeY.HasValue)
            {
                expX = (int)Math.Round(_settings.FreeX.Value + cur.CenterOffsetInWindowPx);
                expY = (int)Math.Round(_settings.FreeY.Value + cur.BodyBottomOffsetInWindowPx);
                _settings.FreeBodyCenterX = expX;
                _settings.FreeBodyBottomY = expY;
                SaveSettingsNoLock();
            }

            return SkinGeometry.WindowBoundsForSkin(cur, dockMode, alignMode, maxLeft, maxRight, workArea, expX, expY);
        }

        private int ComputeMaxAllowedSizeNoLock(Rectangle workArea, string dockMode, string alignMode, int activePreferredBase)
        {
            // Binary search the largest base size whose windows fit horizontally inside workArea with visible bottom anchored at workArea.Bottom.
            int lo = 240, hi = 1400, best = 240;
            while (lo <= hi)
            {
                int mid = (lo + hi) / 2;
                if (FitsBaseSizeNoLock(workArea, dockMode, alignMode, mid, activePreferredBase)) { best = mid; lo = mid + 1; }
                else hi = mid - 1;
            }
            return best;
        }

        private bool FitsBaseSizeNoLock(Rectangle workArea, string dockMode, string alignMode, int baseSizePx, int activePreferredBase)
        {
            RuntimeSlot curSlot = null;
            string id = _previewActive ? _previewAgentId : _currentAgentId;
            if (!string.IsNullOrEmpty(id) && _slots.TryGetValue(id, out curSlot) && !_previewActive && !IsSlotUsableNoLock(curSlot)) curSlot = null;
            SkinDescriptor activeSkin = GetActiveSkinOrFallbackNoLock(curSlot);
            bool mirror = curSlot != null ? CurrentMirrorNoLock(curSlot, dockMode) : false;
            var cur = SkinGeometry.ComputeSize(activeSkin, baseSizePx, mirror);
            cur.BodyBottomY = ResolveVisibleBodyBottomY(activeSkin, curSlot != null ? curSlot.View : null);

            if (dockMode == "none")
            {
                return cur.WindowWidth <= workArea.Width && cur.WindowHeight <= workArea.Height;
            }

            double maxLeft, maxRight;
            ComputeCommonExtentsNoLock(activeSkin, baseSizePx, dockMode, out maxLeft, out maxRight);
            if (alignMode == "edge")
            {
                var edgeRect = SkinGeometry.WindowBoundsForSkin(cur, dockMode, alignMode, 0, 0, workArea, null, null);
                return edgeRect.Left >= workArea.Left && edgeRect.Right <= workArea.Right && edgeRect.Top >= workArea.Top;
            }

            // Center mode: check every enabled, usable skin's window rect fits inside workArea under common anchor.
            bool checkedAny = false;
            foreach (var slot in _slots.Values)
            {
                if (!IsSlotUsableNoLock(slot) || !(slot.Module is ISkinModule)) continue;
                foreach (var sk in _skinCatalog.GetSkins(_assets, slot.Module, false))
                {
                    if (!sk.IsAvailable) continue;
                    bool m = SkinGeometry.ResolveMirrorForRenderer(sk.Renderer, dockMode, _settings.Flip);
                    var sz = SkinGeometry.ComputeSize(sk, baseSizePx, m);
                    var r = SkinGeometry.WindowBoundsForSkin(sz, dockMode, alignMode, maxLeft, maxRight, workArea, null, null);
                    if (r.Left < workArea.Left || r.Right > workArea.Right || r.Top < workArea.Top) return false;
                    checkedAny = true;
                }
            }
            if (!checkedAny)
            {
                var r = SkinGeometry.WindowBoundsForSkin(cur, dockMode, alignMode, maxLeft, maxRight, workArea, null, null);
                if (r.Left < workArea.Left || r.Right > workArea.Right || r.Top < workArea.Top) return false;
            }
            return true;
        }

        private void DisposeViewDirect(ICharacterView view)
        {
            if (view == null) return;
            try { view.Dispose(); } catch { }
        }

        private void DisposeViewSerialized(ICharacterView view)
        {
            lock (_viewSync) { DisposeViewDirect(view); }
        }

        private void RaiseStateChanged()
        {
            var h = StateChanged;
            if (h != null) h();
        }

        private void RaiseNotice(string message)
        {
            if (string.IsNullOrEmpty(message)) return;
            var sl = SafeLogMessage;
            if (sl != null) sl(message);
            var h = NoticeRequested;
            if (h != null) h(message);
        }

        public void Dispose()
        {
            var views = new List<ICharacterView>();
            lock (_gate)
            {
                if (_disposed) return;
                _disposed = true;
                foreach (var slot in _slots.Values)
                {
                    try { if (slot.ActiveCts != null) slot.ActiveCts.Cancel(); } catch { }
                    if (slot.View != null) { views.Add(slot.View); slot.View = null; }
                    try { if (slot.Provider != null) slot.Provider.Dispose(); } catch { }
                }
            }
            lock (_viewSync)
            {
                foreach (var v in views) DisposeViewDirect(v);
            }
        }
    }
}
