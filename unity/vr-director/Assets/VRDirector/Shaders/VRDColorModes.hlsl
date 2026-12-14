// World state color modes for meshes (same globals as PointCloud.shader, set by WorldState):
// _VRDColorMode 0 = own colors, 1 = height above the floor (y), 2 = distance to the viewer.
// Turbo colors like the server's depth videos (red = near / high).
#ifndef VRD_COLOR_MODES
#define VRD_COLOR_MODES

float _VRDColorMode;
float _VRDHeightMin;
float _VRDHeightMax;
float _VRDDepthMax;

// Turbo colormap, polynomial fit (Mikhailov 2019), t in 0..1, sRGB out.
half3 VRDTurbo(float t)
{
    const float4 kR4 = float4(0.13572138, 4.61539260, -42.66032258, 132.13108234);
    const float4 kG4 = float4(0.09140261, 2.19418839, 4.84296658, -14.18503333);
    const float4 kB4 = float4(0.10667330, 12.64194608, -60.58204836, 110.36276771);
    const float2 kR2 = float2(-152.94239396, 59.28637943);
    const float2 kG2 = float2(4.27729857, 2.82956604);
    const float2 kB2 = float2(-89.90310912, 27.34824973);
    t = saturate(t);
    float4 v4 = float4(1.0, t, t * t, t * t * t);
    float2 v2 = v4.zw * v4.z;
    return half3(dot(v4, kR4) + dot(v2, kR2), dot(v4, kG4) + dot(v2, kG2), dot(v4, kB4) + dot(v2, kB2));
}

// Mode color in linear space, or `photo` (already linear) in mode 0.
half3 VRDModeColor(half3 photo, float3 positionWS)
{
    if (_VRDColorMode < 0.5) return photo;
    float dist = length(positionWS - GetCameraPositionWS());
    // Smooth inverse-depth curve so both near foreground (1-5 m) and far walls (10-30 m) keep rich contrast.
    float halfDepth = max(_VRDDepthMax * 0.35, 0.5);
    float depthT = 1.0 / (1.0 + dist / halfDepth);
    float heightT = (positionWS.y - _VRDHeightMin) / max(_VRDHeightMax, 0.01);
    half3 c = _VRDColorMode < 1.5
        ? VRDTurbo(heightT)
        : VRDTurbo(depthT);
    #if UNITY_COLORSPACE_GAMMA
        return c;
    #else
        return SRGBToLinear(c);
    #endif
}
#endif
