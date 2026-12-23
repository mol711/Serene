Shader "Serene/FurnitureOutline"
{
    Properties
    {
        _OutlineColor ("Outline Color", Color) = (0.15, 0.85, 1, 1)
        _OutlineWidth ("Outline Width (pixels)", Float) = 2
    }
    SubShader
    {
        Tags { "Queue"="Transparent" "RenderType"="Transparent" }
        Pass
        {
            Tags { "LightMode"="SRPDefaultUnlit" }
            Cull Front
            ZWrite Off
            ZTest LEqual
            Blend SrcAlpha OneMinusSrcAlpha
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            float4 _OutlineColor;
            float _OutlineWidth;
            struct appdata { float4 vertex : POSITION; float3 normal : NORMAL; };
            struct v2f { float4 position : SV_POSITION; };
            v2f vert(appdata input)
            {
                v2f output;
                output.position = UnityObjectToClipPos(input.vertex);
                float3 normal = UnityObjectToWorldNormal(input.normal);
                float2 direction = mul(UNITY_MATRIX_VP, float4(normal, 0)).xy * _ScreenParams.xy;
                direction /= max(length(direction), 0.0001);
                output.position.xy += direction * (2 * _OutlineWidth / _ScreenParams.xy) * output.position.w;
                return output;
            }
            float4 frag(v2f input) : SV_Target { return _OutlineColor; }
            ENDHLSL
        }
    }
}
