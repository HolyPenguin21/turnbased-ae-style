// Map growth cable (HexSelectionController.Growth). The ribbon mesh is built once per route;
// the growth itself runs here, so the CPU does nothing per frame once a cable exists.
//   uv0.x  0 at the decoration -> 1 at the source end of the ribbon
//   uv0.y  0..1 across the ribbon
//   uv1.x  _Time.y at which the cable starts to grow (far future = hidden, far past = grown)
//   uv1.y  pulse phase 0..1 (keeps neighbouring cables out of step)
//   uv1.z  1 = the source hex is unseen: fade out the last part toward the shared edge;
//          -1 = the decoration's hex is unseen: the ribbon starts at the edge, fade in its first part
Shader "Rustmarch/GrowthCable"
{
    Properties
    {
        _BaseColor("Cable", Color) = (0.27, 0.21, 0.16, 0.92)
        _HeadColor("Growing Head", Color) = (1, 0.82, 0.5, 1)
        _PulseColor("Pulse", Color) = (1, 0.78, 0.42, 0.85)
        _GrowSeconds("Grow Seconds", Range(0.05, 3)) = 0.35
        _HeadLength("Head Length", Range(0.01, 0.5)) = 0.12
        _PulsePeriod("Pulse Period (s)", Range(0.5, 20)) = 4
        _PulseWidth("Pulse Width", Range(0.02, 0.5)) = 0.14
        _EdgeSoftness("Edge Softness", Range(0, 0.5)) = 0.2
    }
    SubShader
    {
        Tags { "RenderType" = "Transparent" "Queue" = "Transparent" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Blend SrcAlpha OneMinusSrcAlpha
        ZWrite Off
        Cull Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _BaseColor, _HeadColor, _PulseColor;
                float _GrowSeconds, _HeadLength, _PulsePeriod, _PulseWidth, _EdgeSoftness;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                float3 timing : TEXCOORD1;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 timing : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = input.uv;
                output.timing = input.timing;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                float along = input.uv.x;
                float age = _Time.y - input.timing.x;
                float progress = smoothstep(0.0, 1.0, saturate(age / max(_GrowSeconds, 0.001)));
                clip(progress - along);

                half4 color = _BaseColor;
                // A bright head runs along while the cable grows.
                float growing = 1.0 - step(1.0, progress);
                float head = growing * (1.0 - saturate((progress - along) / _HeadLength));
                color.rgb = lerp(color.rgb, _HeadColor.rgb, head * _HeadColor.a);
                // Once grown, a pulse travels from the decoration toward its source.
                float phase = frac(age / _PulsePeriod + input.timing.y);
                float travel = phase * (1.0 + 2.0 * _PulseWidth) - _PulseWidth;
                float pulse = (1.0 - growing) * (1.0 - smoothstep(0.0, _PulseWidth, abs(along - travel)));
                color.rgb = lerp(color.rgb, _PulseColor.rgb, pulse * _PulseColor.a);

                float across = abs(input.uv.y * 2.0 - 1.0);
                color.a *= 1.0 - smoothstep(1.0 - _EdgeSoftness, 1.0, across);
                color.a *= lerp(1.0, 1.0 - smoothstep(0.87, 1.0, along), saturate(input.timing.z));
                color.a *= lerp(1.0, smoothstep(0.0, 0.13, along), saturate(-input.timing.z));
                return color;
            }
            ENDHLSL
        }
    }
}
