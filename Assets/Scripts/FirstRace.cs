using UnityEngine;
using System.Collections.Generic;

[DefaultExecutionOrder(500)]
public sealed class FirstRace : MonoBehaviour
{
    [SerializeField] GameObject flagPrefab;
    [SerializeField, Min(1f)] float flagSize = 2f;
    [SerializeField, Min(1f)] float poleHeightScale = 1.4f;
    [SerializeField] Mesh drapeMesh;
    [SerializeField] AnimationClip settle, unfurl;
    [SerializeField] Vector2[] checkpoints;
    [SerializeField] float radius = 8, finish = 320;
    const float Width = 40, Gate = 12;
    [SerializeField, Min(0)] float runout = 140;
    const float MapStart = -20;
    float MapEnd => finish + runout;
    static readonly Color Gold = new Color(1,.68f,.15f), Mint = new Color(.17f,1,.78f);
    readonly Rect[] rocks = {
        new Rect(-5,100,10,11), new Rect(8,197,15,10), new Rect(-26,275,16,12)
    };
    class Post
    {
        public Transform cloth;
        public Animation wave;
        public bool unlocked, inside, dirty;
        public float lift, wind, raisedOffset, restingOffset;
        public SkinnedMeshRenderer source;
        public Mesh fabric;
        public bool opening, firstLift;
        public SkinnedMeshRenderer folds;
        public Mesh foldPose;
        readonly List<Vector3> folded = new List<Vector3>();
        public readonly List<Vector3> vertices = new List<Vector3>();

        public void SetupFabric(Mesh mesh)
        {
            source=cloth.GetComponent<SkinnedMeshRenderer>();
            folds=new GameObject("Drape").AddComponent<SkinnedMeshRenderer>();
            folds.transform.SetParent(cloth,false);
            folds.sharedMesh=mesh;
            folds.forceRenderingOff=true;
            foldPose=new Mesh();
            foldPose.MarkDynamic();
            source.forceRenderingOff=true;
            source.updateWhenOffscreen=true;
            var visible=new GameObject("Fabric",typeof(MeshFilter),typeof(MeshRenderer));
            visible.transform.SetParent(cloth,false);
            visible.GetComponent<MeshRenderer>().sharedMaterials=source.sharedMaterials;
            fabric=new Mesh { name="Checkpoint fabric" };
            fabric.MarkDynamic();
            visible.GetComponent<MeshFilter>().sharedMesh=fabric;
        }

        public void Pose(AnimationClip clip)
        {
            source.BakeMesh(fabric);
            cloth.localPosition=Vector3.up*Mathf.SmoothStep(restingOffset,raisedOffset,lift);
            if(wind>=1) return;

            // Both clips share the same poses so a reversal resumes at the current fold.
            clip.SampleAnimation(folds.gameObject,clip.length*(opening ? wind : 1-wind));
            folds.BakeMesh(foldPose);
            foldPose.GetVertices(folded);
            fabric.GetVertices(vertices);
            float waveWeight=Mathf.SmoothStep(0,1,(wind-.45f)/.55f);
            for(int j=0;j<vertices.Count;j++)
            {
                Vector3 v=folded[j];
                vertices[j]=Vector3.Lerp(v,vertices[j],waveWeight);
            }
            fabric.SetVertices(vertices);
            fabric.RecalculateNormals();
            fabric.RecalculateBounds();
        }
    }
    Post[] posts;
    Horse horse;
    Transform tape;
    GameObject startRing;
    float start, elapsed, hold, groundHeight, fallSpeed, air, initialMax, noticeUntil;
    public enum MapMode { Overview, NorthUp, HeadingUp }
    [Header("Minimap")]
    [SerializeField] MapMode mapMode = MapMode.NorthUp;
    [SerializeField,Range(0,1)] float mapZoom=.65f;
#if UNITY_EDITOR
    [SerializeField] bool showMapDebug=true;
    [SerializeField] bool showSpeedDebug=true;
    float walkCap, runOverride=float.PositiveInfinity;
    float runCap => Mathf.Min(runOverride,MaxForwardSpeed);
    bool walking;
    float MaxForwardSpeed => horse.GetAttributeValue(horse.attributeSystem.SpeedForwardMaxLimit);
#endif
    public MapMode MinimapMode { get => mapMode; set => mapMode=value; }
    public float MinimapZoom { get => mapZoom; set => mapZoom=Mathf.Clamp01(value); }
    const int Diameter=250;
    [SerializeField] Shader radarShader;
    Material radar;
    readonly Vector4[] markers=new Vector4[32];
    [SerializeField] bool interpolateTail=true;
    UnityChan.SpringBone[] tail;
    Quaternion[] lastTail, currentTail;
    bool tailReady;
    bool mapOpen;
    Texture2D paper;
    int level, spawn;
    bool racing, finished, airborne;
    Cinemachine.CinemachineBrain frozenBrain;

    void RestoreCamera()
    {
        if(!frozenBrain) return;
        frozenBrain.enabled=true;
        frozenBrain=null;
    }
    string notice;
    Vector3 previous;
    readonly List<Material> materials = new List<Material>();
    float HP => horse.GetAttributeValue(horse.attributeSystem.Health);
    float MaxHP => horse.GetAttributeValue(horse.attributeSystem.HealthMaxLimit);
    Vector3 Point(int i) => new Vector3(checkpoints[i].x,0,checkpoints[i].y);
    void Heal() => horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.Health,MaxHP);
    void Message(string value) { notice=value; noticeUntil=Time.time+2; }

    Material Paint(Color color, bool glow=false)
    {
        var mat=new Material(Shader.Find("Standard")) {color=color};
        if(glow) { mat.EnableKeyword("_EMISSION"); mat.SetColor("_EmissionColor",color*2); }
        materials.Add(mat);
        return mat;
    }

    Transform Box(string label, Vector3 p, Vector3 size, Material mat, int layer=-1)
    {
        var obj=GameObject.CreatePrimitive(PrimitiveType.Cube);
        obj.name=label;
        obj.transform.SetParent(transform,false);
        obj.transform.position=p;
        obj.transform.localScale=size;
        obj.GetComponent<Renderer>().sharedMaterial=mat;
        if(layer<0) obj.GetComponent<Collider>().enabled=false;
        else obj.layer=layer;
        return obj.transform;
    }

    GameObject Ring(Vector3 p,float r,Material mat)
    {
        var line=new GameObject("Zone").AddComponent<LineRenderer>();
        line.transform.SetParent(transform);
        line.loop=true;
        line.sharedMaterial=mat;
        line.widthMultiplier=.18f;
        line.positionCount=64;
        for(int i=0;i<64;i++)
            line.SetPosition(i,p+Vector3.up*.11f+Quaternion.Euler(0,i*360f/64,0)*Vector3.forward*r);
        return line.gameObject;
    }

    void Start()
    {
        horse=FindObjectOfType<Horse>();
        var springs=horse.GetComponentInChildren<UnityChan.SpringManager>();
        if(springs)
        {
            tail=springs.springBones;
            lastTail=new Quaternion[tail.Length];
            currentTail=new Quaternion[tail.Length];
        }
        radar=new Material(radarShader);
        var blocks=new Vector4[rocks.Length];
        for(int i=0;i<rocks.Length;i++)
            blocks[i]=new Vector4(rocks[i].xMin,rocks[i].yMin,rocks[i].xMax,rocks[i].yMax);
        radar.SetVectorArray("_Blocks",blocks);
        initialMax=MaxHP;
        horse.EnsureSpeedReferences();
        walkCap=horse.InitialWalkSpeed;
        var sand=Paint(new Color(.76f,.52f,.31f));
        var stone=Paint(new Color(.44f,.22f,.14f));
        var green=Paint(Mint,true);
        var yellow=Paint(Gold,true);
        var red=Paint(new Color(.95f,.06f,.05f),true);
        // Leave room to land and slow down beyond the finish ribbon.
        float trackLength=MapEnd-MapStart;
        float trackCenter=(MapEnd+MapStart)/2;
        Box("Mesa",new Vector3(0,-.5f,trackCenter),new Vector3(Width*2,1,trackLength),sand,16);
        foreach(var rect in rocks)
            Box("Sandstone",new Vector3(rect.center.x,3,rect.center.y),new Vector3(rect.width,6,rect.height),stone,18);
        // A climb on the west side ends in an optional eight metre drop.
        Box("Ridge",new Vector3(-30,3.02f,151),new Vector3(14,2,Mathf.Sqrt(42*42+64)),sand,16)
            .rotation=Quaternion.Euler(-Mathf.Atan2(8,42)*Mathf.Rad2Deg,0,0);
        for(int sign=-1;sign<=1;sign+=2)
        {
            Box("Boundary",new Vector3(sign*(Width+.5f),4,trackCenter),new Vector3(1,10,trackLength),stone,18);
            Box("Gate",new Vector3(sign*Gate,3,finish),new Vector3(.35f,6,.35f),yellow);
            for(int z=10;z<finish;z+=20)
                Box("Marker",new Vector3(sign*37,1,z),new Vector3(.3f,2,.3f),yellow);
        }
        startRing=Ring(Vector3.zero,6,green);
        horse.IgnoredHeadObstacleRoot=startRing.transform;
        // Default layer blocks the motor but is outside the camera obstacle mask.
        for(int i=0;i<48;i++)
        {
            var wall=new GameObject("Start boundary");
            wall.transform.SetParent(startRing.transform,false);
            wall.transform.localRotation=Quaternion.Euler(0,i*7.5f,0);
            wall.transform.localPosition=wall.transform.forward*6.15f+Vector3.up*10;
            wall.AddComponent<BoxCollider>().size=new Vector3(.84f,22,.3f);
        }
        paper=MakePaper();
        tape=Box("Finish ribbon",new Vector3(0,1.7f,finish),new Vector3(2*Gate,.45f,.08f),red);
        Box("Finish line",new Vector3(0,.04f,finish),new Vector3(2*Gate,.07f,.6f),yellow);
        posts=new Post[checkpoints.Length];
        for(int i=0;i<posts.Length;i++)
        {
            var obj=Instantiate(flagPrefab,Point(i),Quaternion.identity,transform);
            var post=posts[i]=new Post {cloth=obj.transform.Find("Flag"),wave=obj.GetComponent<Animation>()};
            obj.transform.localScale=Vector3.one*flagSize;
            var pole=obj.transform.Find("Pole");
            pole.localScale=new Vector3(1,poleHeightScale,1);
            post.raisedOffset=pole.GetComponent<MeshFilter>().sharedMesh.bounds.max.y*(poleHeightScale-1);
            post.SetupFabric(drapeMesh);
            post.wave.playAutomatically=false;
            post.wave.Stop();
            Ring(Point(i),radius,yellow);
        }
        Begin();
    }

    void Begin()
    {
        walking=false;
        horse.ForwardSpeedCap=runOverride;
        RestoreCamera();
        racing=finished=false;
        level=1;
        spawn=-1;
        elapsed=hold=noticeUntil=0;
        horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.HealthMaxLimit,initialMax);
        foreach(var p in posts)
        {
            p.wave.Stop();
            p.inside=p.unlocked=false;
            p.wind=p.lift=0;
            p.firstLift=true;
            p.opening=p.dirty=false;
            p.Pose(settle);
            // Suspend the lowest fold 20 cm above the base, including after a restart.
            p.restingOffset=.2f/flagSize-p.fabric.bounds.min.y;
            p.cloth.localPosition=Vector3.up*p.restingOffset;
        }
        tape.gameObject.SetActive(true);
        startRing.SetActive(true);
        Respawn();
        horse.InputReader.enabled=true;
        mapOpen=false;
        start=Time.time+3;
    }

    void Respawn()
    {
        tailReady=false;
        previous=(spawn<0?Vector3.zero:Point(spawn))+Vector3.up*.08f;
        horse.kcc.SetPositionAndRotation(previous,Quaternion.identity);
        horse.kcc.BaseVelocity=Vector3.zero;
        horse.SetHorizontalSpeedAs(0);
        horse.ResetVerticalSpeed();
        airborne=false;
        groundHeight=previous.y;
        hold=0;
        Heal();
    }

    void Update()
    {
        if(finished)
        {
            if(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Begin();
            return;
        }
        if(Input.GetKeyDown(KeyCode.M)) mapOpen=!mapOpen;
        if(Input.GetKeyDown(KeyCode.Escape)) mapOpen=false;
        if(!mapOpen && (Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift)))
            walking=!walking;
        horse.ForwardSpeedCap=walking ? walkCap : runOverride;
        if(!racing && !finished && Time.time>=start)
        {
            startRing.SetActive(false);
            racing=true;
            horse.InputReader.enabled=true;
        }
        if(racing)
        {
            elapsed=Time.time-start;
            if(Input.GetKeyDown(KeyCode.R)) hold=Time.deltaTime;
            else if(!Input.GetKey(KeyCode.R)) hold=0;
            else if(hold>0) hold+=Time.deltaTime;
            if(hold>=1.5f) { Respawn(); Message("Returned to camp"); }
        }
        for(int i=0;i<posts.Length;i++)
        {
            var p=posts[i];
            if(!p.unlocked) continue;
            if(!p.firstLift && !p.inside && p.wind<=0) continue;
            p.lift=Mathf.MoveTowards(p.lift,1,Time.deltaTime/.85f);
            bool blowing=p.opening=(p.inside || p.firstLift) && p.lift>=1;
            if(blowing && !p.wave.isPlaying) p.wave.Play();
            p.wind=Mathf.MoveTowards(p.wind,blowing?1:0,Time.deltaTime/(blowing ? unfurl.length : settle.length));
            if(p.wind>=1) p.firstLift=false;
            if(!blowing && p.wind==0 && p.wave.isPlaying) p.wave.Stop();
            p.dirty=true;
        }
    }

    // SpringManager solves at order 0. Keep physics poses separate from rendered poses.
    void LateUpdate()
    {
        foreach(var p in posts)
            if(p.dirty && p.unlocked) { p.Pose(p.opening ? unfurl : settle); p.dirty=false; }
        if(!tailReady || !interpolateTail) return;
        float t=Mathf.Clamp01((Time.time-Time.fixedTime)/Time.fixedDeltaTime);
        for(int i=0;i<tail.Length;i++)
            tail[i].transform.localRotation=Quaternion.Slerp(lastTail[i],currentTail[i],t);
    }

    void FixedUpdate()
    {
        if(tail!=null && interpolateTail)
        {
            for(int i=0;i<tail.Length;i++)
            {
                Quaternion pose=tail[i].transform.localRotation;
                lastTail[i]=tailReady?currentTail[i]:pose;
                currentTail[i]=pose;
            }
            tailReady=true;
        }
        else tailReady=false;
        if(finished)
        {
            if(horse.IsStableGrounded)
                horse.SetHorizontalSpeedAs(Mathf.MoveTowards(horse.horizontalSpeed,0,7f*horse.RigScale*Time.fixedDeltaTime));
            return;
        }
        var pos=horse.kcc.TransientPosition;
        if(pos.y < -6 || HP<=0)
        {
            Respawn(); Message("Back at camp"); return;
        }
        if(!racing)
        {
            previous=pos;
            if(horse.IsStableGrounded) groundHeight=pos.y;
            return;
        }
        if(!horse.IsStableGrounded && !horse.IsUnstableGrounded)
        {
            if(!airborne) { air=fallSpeed=0; airborne=true; }
            air+=Time.fixedDeltaTime;
            fallSpeed=Mathf.Max(fallSpeed,-horse.kcc.BaseVelocity.y);
        }
        else if(airborne)
        {
            airborne=false;
            float drop=groundHeight-pos.y;
            if(air>.35f && drop>5 && fallSpeed>9)
            {
                int damage=Mathf.CeilToInt((drop-5)*12);
                horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.Health,Mathf.Max(0,HP-damage));
                Message("Fall  -"+damage+" HP");
                if(HP<=0) { Respawn(); Message("Knocked out  /  Back at camp"); return; }
            }
        }

        if(!airborne) groundHeight=pos.y;
        for(int i=0;i<posts.Length;i++)
        {
            var p=posts[i];
            Vector3 delta=pos-Point(i);
            bool inside=Mathf.Abs(delta.y)<4 && new Vector2(delta.x,delta.z).magnitude<=radius+(p.inside ? .35f : 0f);
            if(p.inside==inside) continue;
            p.inside=inside;
            if(!inside) continue;
            spawn=i;
            if(!p.unlocked)
            {
                p.unlocked=true;
                level++;
                horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.HealthMaxLimit,initialMax+10*(level-1));
                Message($"Camp {i+1} unlocked   /   Level {level}");
            }
            else Message("Health restored");
            Heal();

        }

        if(previous.z<finish && pos.z>=finish)
        {
            float t=(finish-previous.z)/(pos.z-previous.z);
            if(Mathf.Abs(Mathf.Lerp(previous.x,pos.x,t))<=Gate)
            {
                finished=true;
                // Keep rendering the last camera pose while the horse coasts.
                frozenBrain=FindObjectOfType<Cinemachine.CinemachineBrain>();
                if(frozenBrain && frozenBrain.enabled) frozenBrain.enabled=false;
                else frozenBrain=null;
                racing=false;
                mapOpen=false;
                horse.InputReader.enabled=false;
                horse.SetTurnInput(0);
                elapsed=Mathf.Max(0,Time.fixedTime-start-(1-t)*Time.fixedDeltaTime);
                tape.gameObject.SetActive(false);
            }
            else Message("Missed gate   /   Cross again from the south");
        }
        previous=pos;
    }

    static void Fill(Rect rect,Color color)
    {
        GUI.color=color;
        GUI.DrawTexture(rect,Texture2D.whiteTexture);
        GUI.color=Color.white;
    }

    static Texture2D MakePaper()
    {
        var tex=new Texture2D(256,256,TextureFormat.RGB24,false);
        var pixels=new Color32[256*256];
        var rng=new System.Random(73);
        for(int y=0;y<256;y++)
        for(int x=0;x<256;x++)
        {
            float edge=Mathf.Min(Mathf.Min(x,255-x),Mathf.Min(y,255-y));
            float grain=Mathf.PerlinNoise(x*.045f,y*.045f);
            float shade=.85f+.17f*grain+.07f*(float)rng.NextDouble()
                -.32f*Mathf.Exp(-edge/9f);
            pixels[y*256+x]=new Color(.98f,.82f,.54f)*shade;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false,true);
        return tex;
    }

    void DrawRadar(Rect rect,Vector2 focus,float zoom,float angle)
    {
        if(Event.current.type!=EventType.Repaint) return;
        float a=angle*Mathf.Deg2Rad;
        radar.SetVector("_View",new Vector4(focus.x,focus.y,Mathf.Cos(a)/zoom,Mathf.Sin(a)/zoom));
        radar.SetVector("_Course",new Vector4(Width,finish,Gate,zoom));
        radar.SetVector("_MapBounds",new Vector4(MapStart,MapEnd,0,0));
        int count=Mathf.Min(posts.Length,markers.Length);
        for(int i=0;i<count;i++)
            markers[i]=new Vector4(checkpoints[i].x,checkpoints[i].y,posts[i].unlocked?1:0,0);
        radar.SetInt("_Count",count);
        radar.SetVectorArray("_Markers",markers);
        Graphics.DrawTexture(rect,Texture2D.whiteTexture,radar);
    }

    void DrawMap(float width,float height,Vector3 pos,GUIStyle style)
    {
        float yaw=horse.transform.eulerAngles.y;
        bool overview=mapOpen || mapMode==MapMode.Overview;
        bool rotate=!mapOpen && mapMode==MapMode.HeadingUp;
        var brown=new Color(.24f,.13f,.07f);
        var dark=new Color(.07f,.09f,.11f,.94f);
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        if(!mapOpen)
        {
            // Heading ribbon, independent of minimap orientation.
            Fill(new Rect(width/2-155,25,310,39),dark);
            string[] dirs={"N","NE","E","SE","S","SW","W","NW"};
            for(int i=0;i<8;i++)
            {
                float delta=Mathf.DeltaAngle(yaw,i*45);
                if(Mathf.Abs(delta)>58) continue;
                style.normal.textColor=i==0?Gold:Color.white;
                GUI.Label(new Rect(width/2+delta*2.25f-20,26,40,30),dirs[i],style);
            }
            Fill(new Rect(width/2-2,55,4,8),Gold);
        }
        float x=mapOpen?width/2:width-153;
        float y=mapOpen?height/2:171;
        float w=mapOpen?564:Diameter, h=mapOpen?552:Diameter;
        var panel=new Rect(x-w/2-9,y-h/2-33,w+18,h+66);
        if(mapOpen)
        {
            Fill(new Rect(0,0,width,height),new Color(0,0,0,.6f));
            GUI.DrawTexture(panel,paper);
            foreach(int sign in new[]{-1,1})
            {
                float top=y+sign*(h/2+33);
                Fill(new Rect(panel.x-15,top-10,panel.width+30,20),brown);
                GUI.DrawTexture(new Rect(panel.x-6,top-8,panel.width+12,16),paper);
            }
        }
#if UNITY_EDITOR
        else if(showMapDebug)
        {
            var debug=new Rect(x-138,y+159,276,116);
            Fill(debug,dark);
            style.normal.textColor=Color.white;
            GUI.Label(new Rect(debug.x,debug.y+5,276,23),"MAP DEBUG",style);
            MinimapMode=(MapMode)GUI.Toolbar(new Rect(debug.x+9,debug.y+31,258,26),
                (int)mapMode,new[]{"Overview","North up","Heading up"});
            GUI.Label(new Rect(debug.x,debug.y+58,276,25),mapMode!=MapMode.Overview?$"Zoom   {mapZoom:P0}":"Fixed overview",style);
            if(mapMode!=MapMode.Overview) MinimapZoom=GUI.HorizontalSlider(new Rect(debug.x+16,debug.y+88,244,18),mapZoom,0,1);
        }
#endif
        style.normal.textColor=mapOpen?brown:Color.white;
        string mode=overview?"OVERVIEW":rotate?"HEADING UP":"NORTH UP";
        GUI.Label(new Rect(panel.x,panel.y+(mapOpen?5:-5),panel.width,26),mapOpen?"STAGE 01   /   COURSE MAP":mode,style);
        GUI.Label(new Rect(panel.x,panel.yMax-(mapOpen?31:21),panel.width,26),mapOpen?"M  /  ESC    Close":"M   Map",style);

        var matrix=GUI.matrix;
        var viewport=new Rect(x-w/2,y-h/2,w,h);
        var center=new Vector2(w/2,h/2);
        float fit=206f/new Vector2(Width*2,MapEnd-MapStart).magnitude;
        float zoom=mapOpen?(h-40)/(MapEnd-MapStart):overview?fit:fit*Mathf.Pow(8,mapZoom);
        Vector2 rider=new Vector2(pos.x,pos.z);
        Vector2 focus=new Vector2(0,(MapStart+MapEnd)/2);
        if(!overview) focus=rider+Vector2.ClampMagnitude(focus-rider,103/zoom*Mathf.Clamp01(1-mapZoom*2));
        Vector2 Map(float east,float north)=>center+new Vector2(east-focus.x,focus.y-north)*zoom;
        Rect Area(float left,float bottom,float span,float length)
        {
            var corner=Map(left,bottom+length);
            return new Rect(corner.x,corner.y,span*zoom,length*zoom);
        }
        void Mark(Vector2 at,float size,Color color)
        {
            Fill(new Rect(at.x-size/2,at.y-size/2,size,size),color);
        }
        if(!mapOpen) DrawRadar(viewport,focus,zoom,rotate?yaw:0);
        else
        {
            GUI.BeginGroup(viewport);
            Fill(new Rect(0,0,w,h),new Color(.36f,.35f,.33f,.48f));
            var land=Area(-Width,MapStart,Width*2,MapEnd-MapStart);
            GUI.DrawTexture(land,paper);
            Fill(Area(-37,130,14,42),new Color(.62f,.41f,.23f));
            foreach(var rock in rocks) Fill(Area(rock.x,rock.y,rock.width,rock.height),Color.gray);
            Fill(Area(-Gate,finish-1,2*Gate,2),new Color(.77f,.13f,.08f));
            Mark(Map(0,0),10,Mint);
            for(int i=0;i<posts.Length;i++)
            {
                var at=Map(checkpoints[i].x,checkpoints[i].y);
                Mark(at,13,brown);
                Mark(at,9,posts[i].unlocked?Mint:Gold);
            }
            GUI.matrix=matrix;
            GUI.EndGroup();
        }
        // Draw the rider in HUD space, independently of the terrain rotation.
        Vector2 offset=Map(pos.x,pos.z)-center;
        if(rotate) offset=Quaternion.Euler(0,0,-yaw)*offset;
        Vector2 player=viewport.center+offset;
        Vector3 forward=horse.transform.forward;
        float angle=rotate ? 0 : Mathf.Atan2(forward.x,forward.z)*Mathf.Rad2Deg;
        GUI.matrix=matrix*Matrix4x4.Translate(player)*Matrix4x4.Rotate(Quaternion.Euler(0,0,angle));
        for(int i=0;i<21;i++)
        {
            float half=i*.48f;
            Fill(new Rect(-half-1,-13+i,2*half+2,2),dark);
            if(i>=4 && i<19)
                Fill(new Rect(1-half,-13+i,2*half-2,1),Color.white);
        }
        GUI.matrix=matrix;
        style.normal.textColor=Color.white;
        if(mapOpen)
        {
            GUI.Label(new Rect(x-250,y-85,155,170),"LEGEND\n\nWhite  /  You\nGold  /  Camp\nMint  /  Unlocked\nGrey  /  Blocked",style);
            for(int i=0;i<posts.Length;i++)
                GUI.Label(new Rect(x+79,y+(focus.y-checkpoints[i].y)*zoom-14,170,28),$"Camp {i+1}",style);
            GUI.Label(new Rect(x+79,y+(focus.y-finish)*zoom-14,170,28),"Finish",style);
            GUI.Label(new Rect(x+79,y+focus.y*zoom-14,170,28),"Start",style);
        }
        var compass=mapOpen?new Vector2(viewport.xMax-49,viewport.y+50):viewport.center;
        for(int i=0;i<4;i++)
        {
            float a=(90*i-(rotate?yaw:0))*Mathf.Deg2Rad;
            var pt=compass+new Vector2(Mathf.Sin(a),-Mathf.Cos(a))*(mapOpen?28:125);
            style.normal.textColor=i==0?Gold:Color.white;
            Fill(new Rect(pt.x-10,pt.y-10,20,20),dark);
            GUI.Label(new Rect(pt.x-10,pt.y-12,20,24),"NESW"[i].ToString(),style);
        }
    }

    void OnGUI()
    {
        if(!horse || posts==null) return;
        float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
        GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        float width=Screen.width/scale;
        var style=new GUIStyle(GUI.skin.label){fontSize=18,fontStyle=FontStyle.Bold};
        style.normal.textColor=Color.white;
        Color ink=new Color(.055f,.075f,.1f,.91f);
        Vector3 pos=horse.transform.position;
        string time=$"{(int)elapsed/60:00}:{elapsed%60:00.00}";
        if(finished)
        {
            var panel=new Rect(width/2-235,Screen.height/scale*.23f-110,470,220);
            Fill(panel,ink);
            Fill(new Rect(panel.x,panel.y,panel.width,4),Gold);
            style.alignment=TextAnchor.MiddleCenter;
            void Row(float y,int size,Color color,string label)
            {
                style.fontSize=size;
                style.normal.textColor=color;
                GUI.Label(new Rect(panel.x,panel.y+y,panel.width,size+14),label,style);
            }
            Row(15,18,Gold,"STAGE 01    /    FINISH");
            Row(46,46,Color.white,time);
            Row(112,17,Mint,$"LEVEL {level}       CAMPS {level-1} / {posts.Length}       HP {HP:0} / {MaxHP:0}");
            Fill(new Rect(panel.x+30,panel.y+158,panel.width-60,1),new Color(1,1,1,.25f));
            Row(171,16,Color.white,"ENTER    /    Race again");
            GUI.matrix=Matrix4x4.identity;
            return;
        }
        Fill(new Rect(24,24,310,126),ink);
        GUI.Label(new Rect(40,33,280,30),"STAGE 01     /     "+time,style);
        GUI.Label(new Rect(40,63,285,30),$"LV {level}     HP {HP:0} / {MaxHP:0}     {level-1}/{posts.Length} camps",style);
        Fill(new Rect(42,97,270,5),Color.gray);
        Fill(new Rect(42,97,270*Mathf.Clamp01(HP/MaxHP),5),Mint);
        if(showSpeedDebug && !mapOpen)
        {
            Fill(new Rect(24,158,310,154),ink);
            float max=MaxForwardSpeed;
            float active=horse.EffectiveForwardCap;
            GUI.Label(new Rect(40,164,285,27),$"SHIFT   {(walking ? "WALK" : "RUN")}     {horse.horizontalSpeed:0.0} / {active:0.0}",style);
            GUI.Label(new Rect(40,194,280,25),$"Walk limit    {walkCap:0.0}",style);
            walkCap=GUI.HorizontalSlider(new Rect(42,223,270,18),walkCap,0.1f,Mathf.Max(walkCap,runCap));
            GUI.Label(new Rect(40,244,280,25),$"Run limit     {runCap:0.0}",style);
            if(max>walkCap)
            {
                float selected=GUI.HorizontalSlider(new Rect(42,274,270,18),runCap,walkCap,max);
                if(!Mathf.Approximately(selected,runCap))
                    runOverride=selected>=max ? float.PositiveInfinity : selected;
            }
        }
        int next=-1;
        for(int i=0;i<posts.Length;i++)
            if(!posts[i].unlocked && checkpoints[i].y>pos.z) { next=i; break; }
        float finishDistance=new Vector2(Mathf.Max(0,Mathf.Abs(pos.x)-Gate),finish-pos.z).magnitude;
        float distance=next<0?finishDistance:Vector3.Distance(pos,Point(next));
        GUI.Label(new Rect(40,109,280,30),(next<0?"Finish":$"Optional camp {next+1}")+$"    {distance:0} m",style);

        style.alignment=TextAnchor.MiddleCenter;
        string banner=!racing?$"START    {Mathf.CeilToInt(start-Time.time)}":
            hold>0?$"Return to camp   {Mathf.Min(100,hold/1.5f*100):0}%":
            Time.time<noticeUntil?notice:"";
        if(banner.Length>0)
        {
            var rect=new Rect(width/2-270,90,540,65);
            Fill(rect,ink);
            style.fontSize=24;
            GUI.Label(rect,banner,style);
        }
        style.fontSize=16;
        var footer=new Rect(width/2-285,655,570,36);
        Fill(footer,ink);
        GUI.Label(footer,$"Hold R to return     /     Camps optional     /     Finish {finishDistance:0} m",style);
        DrawMap(width,Screen.height/scale,pos,style);
        GUI.matrix=Matrix4x4.identity;
    }

    void OnDisable()
    {
        if(horse) horse.ForwardSpeedCap=float.PositiveInfinity;
    }

    void OnDestroy()
    {
        RestoreCamera();
        if(posts!=null) foreach(var p in posts) if(p != null) { Destroy(p.fabric); Destroy(p.foldPose); }
        if(paper) Destroy(paper);
        if(radar) Destroy(radar);
        foreach(var mat in materials) Destroy(mat);
    }
}

