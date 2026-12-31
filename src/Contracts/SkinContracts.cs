using System.Collections.Generic;

namespace AiQuotaPet.Contracts
{
    public sealed class SkinManifest
    {
        public string DisplayName { get; set; }
        public string Renderer { get; set; }
        public float? BodyCenterX { get; set; }
        public float? BodyTopY { get; set; }
        public float? BodyBottomY { get; set; }
    }

    public sealed class SkinDescriptor
    {
        public string AgentId { get; set; }
        public string SkinId { get; set; }
        public string DisplayName { get; set; }
        public string Renderer { get; set; }
        public string AssetDir { get; set; }
        public int CanvasWidth { get; set; }
        public int CanvasHeight { get; set; }
        public float BodyCenterX { get; set; }
        public float BodyTopY { get; set; }
        public float BodyBottomY { get; set; }
        public bool UseBodyHeightScale { get; set; }
        public float ActionMarginX { get; set; }
        public bool IsAvailable { get; set; }
        public string UnavailableReason { get; set; }

        public SkinDescriptor()
        {
            SkinId = "default";
            DisplayName = "default";
            Renderer = "";
            AssetDir = "";
            UnavailableReason = "";
        }

        public SkinDescriptor Clone()
        {
            return (SkinDescriptor)MemberwiseClone();
        }
    }

    public interface ISkinViewValidation
    {
        bool HasUsableSkinFrame { get; }
    }

    public interface ISkinModule
    {
        IList<string> GetSupportedRenderers();
        string ResolveRenderer(string requestedRenderer);
        void ApplySkinDefaults(SkinDescriptor skin, CharacterLayout layout, SkinManifest manifest);
        ICharacterView CreateView(IAssetSource assets, SkinDescriptor skin);
    }

    public sealed class SkinMenuItemInfo
    {
        public string SkinId { get; set; }
        public string DisplayName { get; set; }
        public bool IsActive { get; set; }
        public bool IsPreferred { get; set; }
        public bool IsAvailable { get; set; }
        public string Reason { get; set; }
    }
}
