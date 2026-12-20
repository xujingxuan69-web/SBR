Shader "Hidden/SBR/RaceRadar"
{
    Properties { _MainTex ("Texture", 2D) = "white" {} }
    SubShader
    {
        Cull Off ZWrite Off ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha
        Pass
        {
            CGPROGRAM
            #pragma vertex vert_img
            #pragma fragment frag
            #pragma target 3.0
            #include "UnityCG.cginc"
            float4 _View, _Course, _MapBounds, _Blocks[3], _Markers[32];
            int _Count;
            float4 frag(v2f_img i) : SV_Target
            {
                float2 d=(i.uv-.5)*250;
                float r=length(d);
                clip(125-r);
                float3 rim=float3(.13,.13,.14);
                float3 grey=float3(.35,.35,.33);
                float3 mint=float3(.17,1,.78);
                float2 p=_View.xy+float2(d.x*_View.z+d.y*_View.w,d.y*_View.z-d.x*_View.w);
                float3 c=grey;
                if(abs(p.x)<=_Course.x && p.y>=_MapBounds.x && p.y<=_MapBounds.y)
                {
                    c=float3(.76,.6,.39);
                    if(all(p>=float2(-37,130)) && all(p<=float2(-23,172))) c=float3(.62,.41,.23);
                    [unroll] for(int k=0;k<3;k++)
                        if(all(p>=_Blocks[k].xy) && all(p<=_Blocks[k].zw)) c=grey;
                    if(abs(p.x)<=_Course.z && abs(p.y-_Course.y)*_Course.w<=2) c=float3(1,0,0);
                }
                float dist=length(p)*_Course.w;
                if(dist<=5) c=dist<=4?mint:rim;
                for(int j=0;j<_Count;j++)
                {
                    dist=distance(p,_Markers[j].xy)*_Course.w;
                    if(dist<=5) c=dist>4?rim:lerp(float3(1,.68,.15),mint,_Markers[j].z);
                }
                c=lerp(c,rim,smoothstep(120,121,r));
                #ifndef UNITY_COLORSPACE_GAMMA
                c=GammaToLinearSpace(c);
                #endif
                return float4(c,1-smoothstep(124,125,r));
            }
            ENDCG
        }
    }
}
