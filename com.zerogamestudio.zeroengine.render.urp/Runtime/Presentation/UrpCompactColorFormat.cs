using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace ZeroEngine.Render.Urp
{
    /// <summary>
    /// Shared helper for selecting compact 32-bit floating-point color buffers (B10G11R11_UFloatPack32)
    /// when both Render and Blend usages are supported (critical on Unity 6 D3D11/Vulkan), cutting
    /// Bloom/Post/HDR-lite VRAM and memory bandwidth in half with zero visible banding.
    /// </summary>
    public static class UrpCompactColorFormat
    {
        public static bool SupportsCompactFloat32() =>
            SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Render)
            && SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.Blend);

        public static GraphicsFormat ResolveHdrColorFormat(bool preferCompactFloat32)
        {
            if (preferCompactFloat32 && SupportsCompactFloat32())
                return GraphicsFormat.B10G11R11_UFloatPack32;

            return GraphicsFormat.R16G16B16A16_SFloat;
        }
    }
}
