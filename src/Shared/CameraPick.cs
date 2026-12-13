// W11.4 (phase 7) which camera the teammate's name tag is projected from (PlayerLabels.RenderCamera). Pure rules, offline tested.
namespace TS2MP.Shared
{
    public static class CameraPick
    {
        public const float FullViewport = 0.99f;
        // a gameplay camera that renders the world the teammate stands in: on screen, perspective, full viewport, renders its layer
        public static bool World(bool renderTexture, bool orthographic, int cullingMask, int layerBit, float rectW, float rectH)
        {
            return !renderTexture && !orthographic && (cullingMask & layerBit) != 0 && rectW >= FullViewport && rectH >= FullViewport;
        }
        // a camera drawn after the gameplay camera that replaces the whole view (opaque clear, full viewport) without the teammate
        public static bool Covered(bool above, bool renderTexture, bool opaqueClear, int cullingMask, int layerBit, float rectW, float rectH)
        {
            return above && !renderTexture && opaqueClear && cullingMask != 0 && (cullingMask & layerBit) == 0 && rectW >= FullViewport && rectH >= FullViewport;
        }
        // 0.38.3 negative control: the highest-depth on-screen camera with any culling mask
        public static bool World0383(bool renderTexture, int cullingMask) { return !renderTexture && cullingMask != 0; }
    }
}
