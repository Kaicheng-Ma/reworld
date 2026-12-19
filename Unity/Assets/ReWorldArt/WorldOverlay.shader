Shader "ReWorld/World Overlay"
{
    Properties { _Tint("Preview Tint", Color) = (0.3,0.7,0.48,0.48) }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Blend SrcAlpha OneMinusSrcAlpha
            ZWrite Off
            Cull Back
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex ForScreen
            #pragma fragment Tint
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            CBUFFER_START(UnityPerMaterial)
                half4 _Tint;
            CBUFFER_END
            float4 ForScreen(float3 p : POSITION) : SV_POSITION { return TransformObjectToHClip(p); }
            half4 Tint() : SV_Target { return _Tint; }
            ENDHLSL
        }
    }
}
