Shader "APICSplash"
{
    Properties {
        _MinSize ("Min Size (Low Density)", Range(0.005, 0.1)) = 0.02
        _MaxSize ("Max Size (High Density)", Range(0.05, 0.5)) = 0.15
        
        [HDR] _SplashColor("Splash Color", Color) = (0.9, 0.95, 1.0, 1.0)
        _StretchMultiplier ("Stretch Multiplier", Range(0.0, 0.5)) = 0.05
        _SparkleProbability ("Sparkle Probability", Range(0.0, 1.0)) = 0.1
        
        [HideInInspector] _SpeedThreshold ("Speed Threshold", Float) = 0.5
    }
    SubShader
    {
        Tags { "RenderType"="Transparent" "Queue"="Transparent+20" "RenderPipeline"="UniversalPipeline" }

        Blend One OneMinusSrcAlpha
        ZWrite Off  
        ZTest LEqual
        Cull Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"

            struct APICParticle {
                float3 position;    float mass;
                float3 velocity;    float age;
                float3 c1;          float pad_c1;
                float3 c2;          float pad_c2;
                float3 c3;          float pad_c3;
            };

            StructuredBuffer<APICParticle> _ApicParticle;
            StructuredBuffer<uint> _ActiveParticleListRead;
            Texture3D<float> _VoxelFinalDensity;
            Texture2D<float4> _SweStateRead;
            Texture2D<float> TerrainHeightMap;
            
            float2 _WorldOffset;
            float3 _GridSize;
            float _CellSize;
            float2 _SweGridRes;
            float _dxSwe;
            float _UseVoxelDensity;
            float _MinSize;
            float _MaxSize;
            float4 _SplashColor;
            float _StretchMultiplier;
            float _IsoLevel;
            float _SpeedThreshold;
            float _SparkleProbability;

            struct Varyings { 
                float4 pos : SV_POSITION; 
                float2 uv : TEXCOORD0; 
                float sparkle : TEXCOORD1; 
                float eyeDepth : TEXCOORD2;
            };

            Varyings vert (uint vertexID : SV_VertexID) {
                Varyings OUT;
                
                uint particleIndex = _ActiveParticleListRead[vertexID / 6];
                uint cornerIndex = vertexID % 6;

                APICParticle p = _ApicParticle[particleIndex];
                
                float3 origin_zup = float3(_WorldOffset, -_GridSize.z * _CellSize * 0.5f);

                float3 localPos_zup = p.position - origin_zup;
                int3 idx_zup = (int3)round(localPos_zup / _CellSize);
                int3 gridSize = (int3)_GridSize;

                float density = 0.0f;
                float seaHeight = -1e30f;
                if (_UseVoxelDensity > 0.5f) {
                    if (all(idx_zup >= 0) && all(idx_zup < gridSize))
                        density = _VoxelFinalDensity.Load(int4(idx_zup, 0));
                } else {
                    int2 sweId = clamp(int2((p.position.xy - _WorldOffset) / _dxSwe),
                        0, int2(_SweGridRes) - 1);
                    seaHeight = _SweStateRead.Load(int3(sweId, 0)).x +
                        TerrainHeightMap.Load(int3(sweId, 0));
                }

                float3 unityPos = float3(p.position.x, p.position.z, p.position.y);
                float3 unityVel = float3(p.velocity.x, p.velocity.z, p.velocity.y);
                float speed_particle = length(unityVel);
                
                bool isSplash = speed_particle > _SpeedThreshold &&
                    ((_UseVoxelDensity > 0.5f && density < _IsoLevel * 0.8f) ||
                    (_UseVoxelDensity <= 0.5f && p.position.z > seaHeight + _CellSize));

                if (p.mass <= 0.0f || !isSplash) {
                    OUT.pos = float4(0.0, -99999.0, 0.0, 1.0);
                    OUT.uv = float2(0.0, 0.0);
                    OUT.sparkle = 0.0;
                    OUT.eyeDepth = 0.0;
                    return OUT;
                }

                float densityRatio = saturate(density / max(_IsoLevel * 0.8f, 0.001f));
                float halfSize = lerp(_MinSize, _MaxSize, densityRatio);

                float sparkleAmount = 0.0;
                float hash = frac(sin(particleIndex * 12.9898f) * 43758.5453f);
                
                if (hash < _SparkleProbability) {
                    float phase = frac(sin(particleIndex * 33.33f) * 1333.33f) * 6.283f;
                    float blinkSpeed = frac(sin(particleIndex * 77.77f) * 7777.77f) * 5.0f + 5.0f; 
                    
                    float blink = sin(_Time.y * blinkSpeed + phase);
                    sparkleAmount = smoothstep(0.95f, 1.0f, blink); 
                }
                OUT.sparkle = sparkleAmount;

                // ひし形の頂点
                float2 uvArray[6] = {
                    float2(-1, -1), float2( 1, -1), float2(-1,  1), 
                    float2(-1,  1), float2( 1, -1), float2(  1,  1)  
                };

                float2 uv = uvArray[cornerIndex];
                OUT.uv = uv;

                float3 viewPos = TransformWorldToView(unityPos);
                float3 viewVel = mul((float3x3)UNITY_MATRIX_V, unityVel);
                float speed_view = length(viewVel.xy);
                
                float2 dirY = (speed_view > 0.001f) ? (viewVel.xy / speed_view) : float2(0.0, 1.0);
                float2 dirX = float2(-dirY.y, dirY.x);
                
                // 速度に応じて引き延ばす
                float stretch = 1.0f + speed_view * _StretchMultiplier;
                float2 offset = (dirX * uv.x + dirY * uv.y * stretch) * halfSize;
                viewPos.xy += offset;

                OUT.pos = mul(UNITY_MATRIX_P, float4(viewPos, 1.0));
                OUT.eyeDepth = -viewPos.z;
                return OUT;
            }

            float4 frag (Varyings i) : SV_Target {
                if (_UseVoxelDensity < 0.5f) {
                    float2 screenUV = GetNormalizedScreenSpaceUV(i.pos.xy);
                    float sceneDepth = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams);
                    if (i.eyeDepth >= sceneDepth - 0.02f) discard;
                }
                float shape = abs(i.uv.x) + abs(i.uv.y);
                if (shape > 1.0f) discard;

                float finalAlpha = i.sparkle;
                float3 finalColor = _SplashColor.rgb * i.sparkle * 15.0f;

                return float4(finalColor * finalAlpha, finalAlpha); 
            }
            ENDHLSL
        }
    }
}
