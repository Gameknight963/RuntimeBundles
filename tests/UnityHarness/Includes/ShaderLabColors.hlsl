#ifndef RUNTIME_LAB_COLORS
#define RUNTIME_LAB_COLORS
#include "Nested/ColorScale.hlsl"
float4 LabColor(float4 tint)
{
    float4 color = tint;
#if defined(RED)
    color = float4(0.8, 0.1, 0.2, 1);
#elif defined(BLUE)
    color = float4(0.1, 0.2, 0.9, 1);
#endif
#ifdef EXTRA
    color.rgb *= LAB_SCALE;
#endif
    return color;
}
#endif
