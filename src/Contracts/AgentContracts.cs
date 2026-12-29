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
}
