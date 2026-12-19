Shader "ReWorld/Faceted Diorama"
{
    SubShader
    {
        Tags { "RenderType"="Opaque" "RenderPipeline"="UniversalPipeline" "Queue"="Geometry" }
        Pass
        {
            Name "Facets"
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Back
            ZWrite On
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            struct Attributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                half4 color : COLOR;
                float4 surface : TEXCOORD1;
            };
            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half3 color : COLOR;
                float4 surface : TEXCOORD0;
            };

            // A fixed phase is used only for the editor's water-motion comparison captures.
            float _ReWorldArtPreviewTime;

            Varyings Vert(Attributes i)
            {
                Varyings o;
                o.positionCS = TransformObjectToHClip(i.positionOS);
                half3 normal = normalize(TransformObjectToWorldNormal(i.normalOS));
                half key = saturate(dot(normal, half3(-0.48, 0.78, -0.40)));
                half upward = saturate(normal.y);
                o.color = i.color.rgb * (0.72h + 0.28h * key + 0.09h * upward);
                o.surface = i.surface;
                return o;
            }

            half4 Frag(Varyings i) : SV_Target
            {
                half3 color = i.color;
                float kind = i.surface.z;
                if (kind < 0.5) return half4(color, 1);

                float t = _ReWorldArtPreviewTime > 0.0 ? _ReWorldArtPreviewTime : _Time.y;
                float2 uv = i.surface.xy;
                if (kind < 1.5)
                {
                    // Elliptical wave fronts fade into the banks, with a few open stretches of water.
                    float2 p = uv - float2(-0.11, 0.13);
                    float radius = length(p);
                    float front = frac(radius * 2.5 - t * 0.66 + uv.x * uv.y * 0.08);
                    float wave = 1.0 - smoothstep(0.035, 0.115, abs(front - 0.48));
                    float shoreline = 1.0 - smoothstep(0.65, 0.99, length(uv));
                    float breakInCrest = smoothstep(-0.45, 0.6, uv.x * 0.7 - uv.y * 0.65);
                    color = lerp(color, lerp(color, half3(0.56, 0.80, 0.77), 0.55),
                        wave * shoreline * (0.30 + 0.70 * breakInCrest) * i.surface.w);
                }
                else if (kind < 2.5)
                {
                    // All rows share a downstream axis, so the current continues over the lip.
                    float lane = frac(uv.x * 5.2 + uv.y * 0.19);
                    float ribbons = 1.0 - smoothstep(0.07, 0.22, abs(lane - 0.42));
                    float pulse = frac(uv.y * 7.0 - t * 2.4 + lane * 0.24);
                    float streaks = 1.0 - smoothstep(0.07, 0.30, abs(pulse - 0.50));
                    float edge = smoothstep(0.32, 0.50, abs(uv.x - 0.5));
                    color = lerp(color, half3(0.59, 0.86, 0.83),
                        (0.14 + 0.42 * streaks) * ribbons + 0.12 * edge);
                }
                else
                {
                    // Smaller, overlapping wave fronts mark the water striking the plunge pool.
                    float radius = length(uv);
                    float phase = frac(radius * 3.0 - t * 1.35);
                    float crest = 1.0 - smoothstep(0.08, 0.24, abs(phase - 0.56));
                    float edge = 1.0 - smoothstep(0.37, 0.99, radius);
                    color = lerp(color, half3(0.76, 0.92, 0.87), edge * (0.20 + 0.70 * crest));
                }
                return half4(color, 1);
            }
            ENDHLSL
        }
    }
}
