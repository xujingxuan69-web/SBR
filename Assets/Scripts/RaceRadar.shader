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
            sampler2D _Ground;
            float4 _GroundBounds, _Viewport, _View, _Markers[32];
            float _MapZoom;
            int _Count;
            float2 _Heading, _MapHalfSize;
            float4 _HealthGreen;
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
                float3 inkBlue=float3(.13,.21,.22);
                float3 ivory=float3(1,.985,.91);
                if(_Viewport.z==7)
                {
                    float2 halfSize=max(_Viewport.xy*.5-20,1);
                    float alpha=0, shadow=0;
                    [unroll] for(int j=0;j<8;j++)
                    {
                        float t=_Viewport.w*.82+j*.375;
                        float age=frac(t);
                        float seed=frac(j*.618+floor(t)*.317);
                        float side=(j%2==0)?1:-1;
                        float2 normal=j<6?float2(0,side):float2(side,0);
                        float2 pos=(normal+normal.yx*(seed*1.9-.95))*halfSize;
                        pos+=normal*(1+age*11)+float2((seed-.5)*7,4)*age;
                        float radius=lerp(1.65,.75,age);
                        float dist=length(d-pos);
                        float fade=4*age*(1-age);
                        alpha=max(alpha,fade*(1-smoothstep(radius-.55,radius+.55,dist)));
                        float sd=length(d-pos-float2(.5,-1));
                        shadow=max(shadow,fade*(1-smoothstep(radius-.5,radius+1.3,sd)));
                    }
                    float shade=shadow*.48*(1-alpha);
                    float opacity=alpha+shade;
                    return float4((alpha+float3(.04,.07,.08)*shade)/max(.001,opacity),opacity);
                }
                if(_Viewport.z==6)
                {
                    // Fixed heading pointer. Keep the tip on the centre line as the scale scrolls.
                    float edge=max(abs(d.x)*.84-d.y*.54-3.8,d.y-5);
                    float3 pointer=lerp(inkBlue,ivory,smoothstep(1,2,-edge));
                    #ifndef UNITY_COLORSPACE_GAMMA
                    pointer=GammaToLinearSpace(pointer);
                    #endif
                    return float4(pointer,1-smoothstep(-.5,.5,edge));
                }
                if(_Viewport.z==5)
                {
                    float2 m=.5*_Viewport.xy-abs(d);
                    float edge=min(min(m.x,m.y),(m.x+m.y-16)*.7071);
                    float3 sheet=lerp(float3(.67,.73,.68),float3(.985,.97,.89),smoothstep(1,3,edge));
                    // A continuous paper grain across the backing, independent of the map and labels.
                    float2 paperUV=i.uv*_Viewport.xy;
                    float2 fiber=floor(paperUV*float2(.38,1.3));
                    float grain=frac(52.982*frac(dot(fiber,float2(.06711,.00584))))-.5;
                    float wash=1-smoothstep(3,110,edge);
                    sheet+=smoothstep(2,5,edge)*(grain*.025-wash*float3(.009,.017,.032));
                    if(d.y<0 && m.y<6) sheet*=.91;
                    #ifndef UNITY_COLORSPACE_GAMMA
                    sheet=GammaToLinearSpace(sheet);
                    #endif
                    return float4(sheet,smoothstep(0,1,edge));
                }
                if(_Viewport.z==4)
                {
                    float along=dot(d,_Heading);
                    float side=dot(d,float2(_Heading.y,-_Heading.x));
                    float3 compass=compassMark(d,r,52)?inkBlue:ivory;
                    if(abs(side)<9*(1-abs(along)/39))
                        compass=(along>0?float3(.83,.30,.19):inkBlue)*(side>0?.83:1);
                    if(r<5) compass=r<3?ivory:inkBlue;
                    #ifndef UNITY_COLORSPACE_GAMMA
                    compass=GammaToLinearSpace(compass);
                    #endif
                    return float4(compass,1-smoothstep(52,54,r));
                }
                if(_Viewport.z==3)
                {
                    float2 m=(.5-abs(i.uv-.5))*float2(26*_Viewport.x/_Viewport.y,26);
                    float edge=min(min(m.x,m.y),.7071*(m.x+m.y-5));
                    float bottom=i.uv.y*26;
                    float face=min(edge,bottom-2.5);
                    float3 key=lerp(float3(.58,.64,.64),ivory,smoothstep(.9,1.8,face));
                    key=lerp(inkBlue,key,smoothstep(.8,1.8,edge));
                    #ifndef UNITY_COLORSPACE_GAMMA
                    key=GammaToLinearSpace(key);
                    #endif
                    return float4(key,smoothstep(0,1,edge));
                }
                // Elliptical end caps follow the slope of the health strip.
                if(_Viewport.z>1.5)
                {
                    float x=abs(d.x);
                    float y=abs(d.y-d.x*.018);
                    float capX=max(0,x-(_Viewport.x*.5-10));
                    float edge=length(float2(capX*.7,y))-7;
                    float aa=max(.25,fwidth(edge)*.5);
                    // Keep the fill boundary slightly rounded.
                    float dx=(i.uv.x-_Viewport.w)*_Viewport.x;
                    float corner=max(0,y-4);
                    float curve=3-sqrt(max(0,9-corner*corner));
                    float blendWidth=max(.25,fwidth(dx)*.5);
                    float fill=1-smoothstep(-blendWidth,blendWidth,dx+curve);
                    if(_Viewport.w<=0 || _Viewport.w>=1) fill=_Viewport.w;
                    // SetVector supplies display RGB directly for these IMGUI indicators.
                    float3 color=_HealthGreen.rgb;
                    float opacity=lerp(.5,1,fill);
                    return float4(color*(fill/opacity),opacity*(1-smoothstep(-aa,aa,edge)));
                }
                // R key indicator: only the completed arc is visible.
                if(_Viewport.w>0)
                {
                    float arc=frac(atan2(d.x,d.y+.0001)/(2*UNITY_PI)+1);
                    float edge=abs(r-22);
                    float coverage=step(arc,_Viewport.w)*(1-smoothstep(2.75,3.75,edge));
                    return float4(_HealthGreen.rgb,coverage);
                }
                float radius=_Viewport.x*.5;
                if(_Viewport.z<.5) clip(radius-r);
                float opacity=1;
                float3 mint=float3(.17,1,.78);
                float2 p=_View.xy+float2(d.x*_View.z+d.y*_View.w,d.y*_View.z-d.x*_View.w);
                float2 uv=(p-_GroundBounds.xy)*_GroundBounds.zw+.5;
                float3 ground=tex2D(_Ground,saturate(uv)).rgb;
                #ifndef UNITY_COLORSPACE_GAMMA
                ground=LinearToGammaSpace(ground);
                #endif
                bool atlas=_Viewport.z>.5;
                float3 c=lerp(ground,ivory,.28);
                float outside=max(abs(uv.x-.5),abs(uv.y-.5));
                c=lerp(c,float3(.89,.92,.81),smoothstep(.47,.5,outside));
                if(atlas)
                {
                    // Keep flat ground free of contour marks. Soften only the outer margin.
                    float2 beyond=max(abs(p-_GroundBounds.xy)-_MapHalfSize,0);
                    float margin=length(beyond)*_MapZoom;
                    c=lerp(c,ivory,.16*smoothstep(0,180,margin));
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
                    float2 cloth=q-float2(1,lerp(5.5,7,marker.z));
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
                    if(dist<3.5) c=lerp(accent,ink,smoothstep(2,2.8,dist));
                }
                if(!atlas)
                {
                    float inset=radius-r;
                    float axis=min(abs(d.x),abs(d.y));
                    float diamond=axis+abs(inset-6);
                    float rim=max(6-inset,7-diamond);
                    c=lerp(c,inkBlue,smoothstep(-1,0,rim));
                    float trim=max(min(inset-1.8,4.5-inset),5-diamond);
                    c=lerp(c,ivory,smoothstep(-.55,.55,trim));
                    opacity=smoothstep(0,1,inset);
                }
                #ifndef UNITY_COLORSPACE_GAMMA
                c=GammaToLinearSpace(c);
                #endif
                return float4(c,opacity);
            }
            ENDCG
        }
    }
}
