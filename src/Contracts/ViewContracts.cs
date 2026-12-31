using System.Collections.Generic;
using System.Drawing;

namespace AiQuotaPet.Contracts
{
    public interface IDrawSurface
    {
        Graphics Graphics { get; }
        int Width { get; }
        int Height { get; }
    }

    public sealed class CharacterFrame
    {
        public string AgentId { get; set; }
        public string SkinId { get; set; }
        public float BodyCenterX { get; set; }
        public float BodyTopY { get; set; }
        public float BodyBottomY { get; set; }
        public bool UseBodyHeightScale { get; set; }
        public float ActionMarginX { get; set; }
        public QuotaSnapshot Snapshot { get; set; }
        public SustainedState State { get; set; }
        public ShortActionKind ShortAction { get; set; }
        public float ActionProgress { get; set; }
        public string ActionDeltaText { get; set; }
        public bool IsUpdating { get; set; }
        public bool IsStale { get; set; }
        public bool IsExhaustedExplicit { get; set; }
        public bool Mirror { get; set; }
        public int CanvasWidth { get; set; }
        public int CanvasHeight { get; set; }
        public bool IsTestMode { get; set; }
        public List<string> AttentionKeys { get; set; }
        public bool PreviewFreeze { get; set; }

        public CharacterFrame()
        {
            Snapshot = new QuotaSnapshot();
            ActionDeltaText = "";
            CanvasWidth = 1000;
            CanvasHeight = 1000;
            AttentionKeys = new List<string>();
        }
    }
}
