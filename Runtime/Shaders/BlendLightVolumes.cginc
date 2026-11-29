// Optional VRC Light Volumes (https://github.com/REDSIM/VRCLightVolumes) ambient light for the Blend Property shaders.
// The include is bundled (MIT, see LightVolumes/LICENSE.md), so nothing breaks without the package. A material's
// "VRC Light Volumes" toggle uses the volumes only when the world has them; otherwise the shader lights as before.
// Include after UnityCG.cginc (surface shaders: after UnityPBSLighting.cginc to get the StandardLV lighting model).
#ifndef BLEND_LIGHT_VOLUMES_INCLUDED
#define BLEND_LIGHT_VOLUMES_INCLUDED

#include "LightVolumes/LightVolumes.cginc"

float _LightVolumes;

bool BlendUseLightVolumes() { return _LightVolumes > 0.5 && LightVolumesEnabled() > 0; }

// L1 light from the volumes (and point light volumes) at a world point, facing n
float3 BlendLightVolume(float3 worldPos, float3 n)
{
    float3 L0, L1r, L1g, L1b;
    LightVolumeSH(worldPos, L0, L1r, L1g, L1b, 0, n);
    return LightVolumeEvaluate(n, L0, L1r, L1g, L1b);
}

#ifdef UNITY_PBS_LIGHTING_INCLUDED
// Standard, with the diffuse ambient from the volumes. Use: #pragma surface surf StandardLV ...
inline half4 LightingStandardLV(SurfaceOutputStandard s, float3 viewDir, UnityGI gi) { return LightingStandard(s, viewDir, gi); }

inline void LightingStandardLV_GI(SurfaceOutputStandard s, UnityGIInput data, inout UnityGI gi)
{
    LightingStandard_GI(s, data, gi);
    #ifndef LIGHTMAP_ON // lightmapped objects keep their lightmap
    [branch] if (BlendUseLightVolumes()) gi.indirect.diffuse = BlendLightVolume(data.worldPos, s.Normal) * s.Occlusion;
    #endif
}
#endif

#endif
