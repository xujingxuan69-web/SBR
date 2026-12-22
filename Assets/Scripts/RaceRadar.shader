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
            float4 _Oval, _Viewport, _View, _Course, _Markers[32];
            int _Count;
            sampler2D _MainTex;
            float2 _Heading;
            float4 _Hover;
            bool compassMark(float2 v,float r,float outer)
            {
                float tick=abs(frac(atan2(v.y,v.x+.0001)*16/UNITY_PI+.5)-.5);
                float inset=outer-r;
                return abs(inset)<1 || abs(inset-10)<.7 || (inset>0 && inset<8 && tick<.08);
            }

            float4 frag(v2f_img i) : SV_Target
            {
                float2 d=(i.uv-.5)*_Viewport.xy;
                float r=length(d);
                // A positive fourth component selects the R key hold indicator.
                if(_Viewport.w>0)
                {
                    float arc=frac(atan2(d.x,d.y+.0001)/(2*UNITY_PI)+1);
                    float edge=abs(r-22);
                    float coverage=1-smoothstep(2,3,edge);
                    float fill=step(arc,_Viewport.w)*(1-smoothstep(1,2,edge));
                    float3 color=lerp(float3(.08,.06,.04),float3(1,.82,.29),fill);
                    #ifndef UNITY_COLORSPACE_GAMMA
                    color=GammaToLinearSpace(color);
                    #endif
                    return float4(color,coverage);
                }
                float radius=_Viewport.x*.5;
                if(_Viewport.z<.5) clip(radius-r);
                float3 rim=float3(.13,.13,.14);
                float3 mint=float3(.17,1,.78);
                float2 p=_View.xy+float2(d.x*_View.z+d.y*_View.w,d.y*_View.z-d.x*_View.w);
                float2 radial=float2(p.x+_Oval.x,p.y-clamp(p.y,_Oval.y,_Oval.z));
                float lane=abs(length(radial)-_Oval.x);
                float3 c=float3(.18,.29,.22);
                bool atlas=_Viewport.z>.5;
                float3 sepia=float3(.34,.18,.09);
                if(atlas)
                {
                    c=tex2D(_MainTex,i.uv).rgb;
                    #ifndef UNITY_COLORSPACE_GAMMA
                    c=LinearToGammaSpace(c);
                    #endif
                    float2 margin=_Viewport.xy*.5-abs(d);
                    float border=min(margin.x,margin.y);
                    if(abs(border-14)<1 || abs(border-18)<.5) c=sepia;
                    float2 grid=abs(frac(d/52+.5)-.5)*52;
                    if(border>18 && min(grid.x,grid.y)<.5) c=lerp(c,sepia,.12);
                    float2 v=d-_Viewport.xy*.5+104;
                    float ring=length(v);
                    if(ring<62)
                    {
                        if(compassMark(v,ring,59)) c=sepia;
                        float along=dot(v,_Heading);
                        float side=dot(v,float2(_Heading.y,-_Heading.x));
                        if(abs(side)<10*(1-abs(along)/46))
                            c=(along>0?float3(.78,.16,.08):sepia)*(side>0?.8:1);
                        if(ring<5) c=ring<3?float3(1,.84,.52):sepia;
                    }
                }
                if(lane<=_Oval.w) c=atlas?float3(.72,.53,.31):float3(.76,.6,.39);
                if(abs(lane-_Oval.w)*_Course.w<.85) c=atlas?sepia:float3(.93,.9,.81);
                if(atlas && abs(p.x)<=_Oval.w && abs(p.y)*_Course.w<=2) c=float3(.08,.4,.28);
                if(atlas && _Hover.z>0)
                {
                    float h=length(d-_Hover.xy);
                    c=lerp(c,float3(1,.85,.24),.85*(1-smoothstep(17,27,h)));
                    c=lerp(c,float3(.48,.25,.03),1-smoothstep(1,2,abs(h-20)));
                    c=lerp(c,float3(1,1,.87),1-smoothstep(.5,1.5,abs(h-18)));
                }
                if(!atlas)
                {
                    float2 q=abs(d-_Course.xy);
                    float edge=max(abs(q.x-q.y)-3,q.x+q.y-16);
                    if(edge<4) c=edge<0?float3(.52,.045,.055):(edge<2?float3(1,1,1):float3(0,0,0));
                }
                for(int j=0;j<_Count;j++)
                {
                    // Screen-space flag: keep it upright at every heading and zoom.
                    float3 marker=_Markers[j].xyz;
                    float2 q=d-marker.xy;
                    if(abs(q.x)>18 || q.y < -5 || q.y>21) continue;
                    float3 accent=lerp(float3(1,.68,.15),mint,marker.z);
                    float3 ink=float3(.035,.035,.045);
                    if(abs(q.x)<2 && q.y>=0) c=abs(q.x)<1?accent:ink;
                    float2 cloth=q-float2(1,7);
                    float cellHeight=lerp(3,4,marker.z);
                    float flagHeight=3*cellHeight;
                    if(all(cloth>=-1) && all(cloth<float2(17,flagHeight+1)))
                    {
                        c=ink;
                        if(all(cloth>=0) && all(cloth<float2(16,flagHeight)))
                        {
                            float2 cell=floor(cloth/float2(4,cellHeight));
                            if(fmod(cell.x+cell.y,2)<1) c=float3(1,1,1);
                        }
                    }
                    float dist=length(q);
                    if(dist<=5) c=dist>4?ink:accent;
                }
                if(!atlas && r>radius-14)
                {
                    c=compassMark(d,r,radius-2)?float3(.94,.79,.52):rim;
                }
                #ifndef UNITY_COLORSPACE_GAMMA
                c=GammaToLinearSpace(c);
                #endif
                return float4(c,_Viewport.z>.5?1:1-smoothstep(radius-1,radius,r));
            }
            ENDCG
        }
    }
}
