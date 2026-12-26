// Alev, duman ve köpük parçacıkları. Renk = _BaseColor × mesh köşe rengi × parçacık rengi. _Unlit: 1 alev, 0 ışıklı duman/köpük.
// Fark: kameraya yakın pikseller ve kamera ile izlenen oyuncunun arasına giren pikseller dither ile atılır.
// Neden dither, neden Transparent değil: CameraFadeLit ile aynı gerekçe. Opak kuyrukta kalır, sıralama ve üst üste binen
// topların koyulaşması derdi yoktur; aynı desen arka arkaya duran topların hepsinde aynı pikseli açar.
// Kamera _WorldSpaceCameraPos'tur, izlenen oyuncuyu FireViewFade her kamera için ayrı yazar; tek kamera varsayılmaz.
// Build: Resources altında ve anahtarları multi_compile olduğu için malzemesi koddan doğsa da varyantları ayıklanmaz.
Shader "RescueTeam/FireParticle"
{
    Properties
    {
        [MainColor] _BaseColor("Color", Color) = (1,1,1,1)
        _Unlit("Unlit", Range(0, 1)) = 0
        _FadeNear("Bu uzaklıkta hiç görünmez (m)", Float) = 0.7
        _FadeFar("Bu uzaklıkta tam görünür (m)", Float) = 2
        _FocusFloor("Oyuncunun önünde kalan görünürlük", Range(0, 1)) = 0
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" "RenderPipeline" = "UniversalPipeline" "IgnoreProjector" = "True" }
        Cull Back
        ZWrite On

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

        CBUFFER_START(UnityPerMaterial)
            half4 _BaseColor;
            half _Unlit;
            float _FadeNear;
            float _FadeFar;
            half _FocusFloor;
        CBUFFER_END

        float4 _RescueFireFocus; // izlenen oyuncunun ayağı (xyz) ve boyu (w); boy 0 ise oyuncu yok

        struct Attributes
        {
            float4 positionOS : POSITION;
            float3 normalOS : NORMAL;
            half4 color : COLOR;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };

        struct Varyings
        {
            float4 positionCS : SV_POSITION;
            float3 positionWS : TEXCOORD0;
            half3 normalWS : TEXCOORD1;
            half4 color : COLOR;
            half fog : TEXCOORD2;
            UNITY_VERTEX_OUTPUT_STEREO
        };

        Varyings FireVertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            UNITY_SETUP_INSTANCE_ID(input);
            UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
            output.positionWS = TransformObjectToWorld(input.positionOS.xyz);
            output.positionCS = TransformWorldToHClip(output.positionWS);
            output.normalWS = TransformObjectToWorldNormal(input.normalOS);
            output.color = input.color * _BaseColor;
            output.fog = ComputeFogFactor(output.positionCS.z);
            return output;
        }

        float FireVisibility(float3 p)
        {
            float3 eye = GetCameraPositionWS();
            float3 toPixel = p - eye;
            float visibility = smoothstep(_FadeNear, _FadeFar, length(toPixel));
            if (_RescueFireFocus.w > 0.0)
            {
                // Pikselin ışını oyuncunun derinliğine uzatılır; gövde çizgisine yakın geçiyorsa oyuncuyu kapatıyordur
                float3 toBody = _RescueFireFocus.xyz + float3(0, _RescueFireFocus.w * 0.5, 0) - eye;
                float range = max(length(toBody), 1e-3);
                float along = dot(toPixel, toBody / range);
                if (range > 0.6 && along > 0.01)
                {
                    float3 q = eye + toPixel * (range / along) - _RescueFireFocus.xyz;
                    q.y -= clamp(q.y, 0.0, _RescueFireFocus.w);
                    float open = max(smoothstep(0.35, 0.95, length(q)), smoothstep(range - 0.1, range + 0.5, along));
                    visibility *= lerp(_FocusFloor, 1.0, open);
                }
            }
            return visibility;
        }

        void FireClip(Varyings input)
        {
            float2 pixel = floor(input.positionCS.xy);
            float threshold = frac(52.9829189 * frac(dot(pixel, float2(0.06711056, 0.00583715))));
            clip(FireVisibility(input.positionWS) - max(threshold, 1e-3));
        }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex FireVertex
            #pragma fragment FireFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            half4 FireFragment(Varyings input) : SV_Target
            {
                FireClip(input);
                half3 color = input.color.rgb;
                if (_Unlit < 0.5)
                {
                    InputData data = (InputData)0;
                    data.positionWS = input.positionWS;
                    data.normalWS = NormalizeNormalPerPixel(input.normalWS);
                    data.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    data.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                    data.bakedGI = SampleSH(data.normalWS);
                    data.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                    data.shadowMask = half4(1, 1, 1, 1);
                    SurfaceData surface = (SurfaceData)0;
                    surface.albedo = color;
                    surface.alpha = 1;
                    surface.occlusion = 1;
                    color = UniversalFragmentBlinnPhong(data, surface).rgb;
                }
                float fogCoord = InitializeInputDataFog(float4(input.positionWS, 1.0), input.fog);
                return half4(MixFog(color, fogCoord), 1);
            }
            ENDHLSL
        }

        // Derinlik geçişleri aynı pikselleri atar: SSAO ve derinlik dokusu arkadaki sahneyi görür
        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ColorMask R

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex FireVertex
            #pragma fragment DepthFragment
            half DepthFragment(Varyings input) : SV_Target
            {
                FireClip(input);
                return input.positionCS.z;
            }
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex FireVertex
            #pragma fragment DepthNormalsFragment
            half4 DepthNormalsFragment(Varyings input) : SV_Target
            {
                FireClip(input);
                return half4(NormalizeNormalPerPixel(input.normalWS), 0);
            }
            ENDHLSL
        }
    }
}
