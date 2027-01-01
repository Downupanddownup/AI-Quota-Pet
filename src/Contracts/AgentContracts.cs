using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;

namespace AiQuotaPet.Contracts
{
    public sealed class AgentDescriptor
    {
        public string Id { get; set; }
        public string DisplayName { get; set; }
        public string DefaultSkin { get; set; }
        public List<string> ProcessNames { get; set; }
        public List<MetricDefinition> Metrics { get; set; }
        public List<string> RequiredMetricKeys { get; set; }
        public string IconAsset { get; set; }
        public int DefaultSizePx { get; set; }

        public AgentDescriptor()
        {
            DefaultSkin = "default";
            ProcessNames = new List<string>();
            Metrics = new List<MetricDefinition>();
            RequiredMetricKeys = new List<string>();
            DefaultSizePx = 454;
        }
    }

    public interface IAgentModule
    {
        AgentDescriptor Describe();
        IQuotaProvider CreateProvider();
        IQuotaPolicy CreatePolicy();
        ICharacterView CreateView(IAssetSource assets);
    }

    public interface IQuotaProvider : IDisposable
    {
        Task<QuotaSnapshot> ReadAsync(System.Threading.CancellationToken cancellation);
        System.Threading.Tasks.Task SuspendAsync();
    }

    public interface IQuotaPolicy
    {
        QuotaDecision Evaluate(QuotaSnapshot previous, QuotaSnapshot current);
    }

    public interface ICharacterView : IDisposable
    {
        void Draw(IDrawSurface surface, CharacterFrame frame);
    }

    public interface IResourceReleasable
    {
        void ReleaseHeavyResources();
    }

    public interface IMirrorPolicy
    {
        bool ResolveMirror(string dockMode, bool flipExtra);
    }

    public interface IBodyBottomAnchorPolicy
    {
        float GetVisibleBottomAnchorY();
    }

    public interface IActionTiming
    {
        int GetActionDurationMs(ShortActionKind kind);
    }

    public interface ICanvasLayoutInfo
    {
        int LayoutCanvasWidth { get; }
        int LayoutCanvasHeight { get; }
    }

    public interface IAssetSource
    {
        string ResolvePath(string relativePath);
        Image LoadImage(string relativePath);
        string ReadText(string relativePath);
    }

    /// <summary>Optional lifecycle signals for modules that need to suppress replay animations on entry/hide.</summary>
    public interface IAgentRuntimeAware
    {
        void OnAgentActivated();
        void OnAgentDeactivated();
        void OnWindowHidden();
    }

    /// <summary>Optional module-owned tray summary and detailed hover text.</summary>
    public interface IAgentUiTextProvider
    {
        string BuildSummary(CharacterFrame frame);
        string BuildHoverText(CharacterFrame frame);
    }

    public sealed class PreviewMenuItem
    {
        public string Label { get; set; }
        public string ScenarioId { get; set; }
        public bool SeparatorBefore { get; set; }
    }

    public sealed class QuotaPreviewScenario
    {
        public QuotaSnapshot Snapshot { get; set; }
        public SustainedState State { get; set; }
        public ShortActionKind Action { get; set; }
        public bool Freeze { get; set; }
        public float FreezeProgress { get; set; }
        public string DeltaText { get; set; }
        public bool Stale { get; set; }
        public QuotaPreviewScenario() { DeltaText = ""; FreezeProgress = 0.4f; }
    }

    /// <summary>Optional module-owned preview scenarios (avoids hard-coded percentage samples for currency modules).</summary>
    public interface IQuotaPreviewProvider
    {
        IList<PreviewMenuItem> GetPreviewItems();
        QuotaPreviewScenario CreatePreview(string scenarioId);
    }
}
