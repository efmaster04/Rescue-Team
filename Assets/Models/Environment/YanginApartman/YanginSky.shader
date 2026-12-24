// Gün batımı gökyüzü: yalnız yüksekliğe bağlı dört duraklı renk geçişi (Blender render'ındaki RENDER_Sunset ile aynı duraklar).
Shader "RescueTeam/YanginSky"
{
    Properties
    {
        _Horizon ("Ufuk", Color) = (0.953, 0.745, 0.518, 1)
        _Low ("Alçak (0.10)", Color) = (0.961, 0.812, 0.627, 1)
        _Mid ("Orta (0.32)", Color) = (0.918, 0.839, 0.737, 1)
        _Top ("Tepe (0.75)", Color) = (0.725, 0.714, 0.737, 1)
    }
    SubShader
    {
        Tags { "Queue"="Background" "RenderType"="Background" "PreviewType"="Skybox" }
        Cull Off ZWrite Off
        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"
            half4 _Horizon, _Low, _Mid, _Top;
            struct v2f { float4 pos : SV_POSITION; float3 dir : TEXCOORD0; };
            v2f vert (float4 v : POSITION)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v);
                o.dir = v.xyz;
                return o;
            }
            half4 frag (v2f i) : SV_Target
            {
                float h = saturate(normalize(i.dir).y);
                half4 c = lerp(_Horizon, _Low, saturate(h / 0.10));
                c = lerp(c, _Mid, saturate((h - 0.10) / 0.22));
                return lerp(c, _Top, saturate((h - 0.32) / 0.43));
            }
            ENDHLSL
        }
    }
}
