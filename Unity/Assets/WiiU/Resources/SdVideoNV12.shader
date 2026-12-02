// Converts the Wii U H.264 decoder's NV12 output (Y plane + interleaved UV plane) to RGB.
// Used by SdVideoPlayer via Graphics.Blit; lives in Resources so Shader.Find includes it in builds.
Shader "Hidden/SdVideoNV12"
{
    Properties
    {
        _MainTex ("Y", 2D) = "black" {}
        _UVTex ("UV", 2D) = "gray" {}
    }
    SubShader
    {
        ZTest Always Cull Off ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #include "UnityCG.cginc"

            sampler2D _MainTex;
            sampler2D _UVTex;
            float4 _Scale;          // xy = visible size / texture size, zw = crop offset
            float _Flip;            // 1 = decoder rows are top-first
            float _YAlpha;          // 1 = Y is in an Alpha8 texture
            float _UVInterleaved;   // 1 = UV is an Alpha8 texture of pitch width (U,V,U,V...)
            float _UVPitch;

            fixed4 frag (v2f_img i) : SV_Target
            {
                float v = _Flip > 0.5 ? 1.0 - i.uv.y : i.uv.y;
                float2 uv = float2(i.uv.x, v) * _Scale.xy + _Scale.zw;

                float4 ys = tex2D(_MainTex, uv);
                float y = lerp(ys.r, ys.a, _YAlpha);

                float2 c;
                if (_UVInterleaved > 0.5)
                {
                    float col = floor(uv.x * _UVPitch * 0.5);
                    c.x = tex2D(_UVTex, float2((2.0 * col + 0.5) / _UVPitch, uv.y)).a;
                    c.y = tex2D(_UVTex, float2((2.0 * col + 1.5) / _UVPitch, uv.y)).a;
                }
                else
                {
                    c = tex2D(_UVTex, uv).rg;
                }

                // BT.709, limited range
                y = (y - 16.0 / 255.0) * 1.164;
                c -= 0.5;
                float3 rgb = float3(y + 1.793 * c.y,
                                    y - 0.213 * c.x - 0.533 * c.y,
                                    y + 2.112 * c.x);
                return fixed4(saturate(rgb), 1.0);
            }
            ENDCG
        }
    }
}
