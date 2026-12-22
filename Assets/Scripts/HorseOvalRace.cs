using UnityEngine;
using System.Collections.Generic;

[DefaultExecutionOrder(500)]
public sealed class HorseOvalRace : MonoBehaviour
{
    [SerializeField] GameObject flagPrefab;
    [SerializeField, Min(1f)] float flagSize = 2f;
    [SerializeField, Min(1f)] float poleHeightScale = 1.4f;
    [SerializeField] Mesh drapeMesh;
    [SerializeField] AnimationClip settle, unfurl;
    [SerializeField] Vector2[] checkpoints;
    [SerializeField] float radius = 8, finish = -12;
    const float CampHeight=8f, MinimumWaveTime=1.25f;
    const float Gate=Oval.HalfWidth;

    static class Oval
    {
        public const float Radius=65, HalfWidth=10, South=-20, North=300;
        public static Quaternion Facing(Vector3 pos)
        {
            float z=pos.z-Mathf.Clamp(pos.z,South,North);
            return Quaternion.Euler(0,-Mathf.Atan2(z,pos.x+Radius)*Mathf.Rad2Deg,0);
        }
    }
    // X lane, height and lip Z for the two infield drops.
    static readonly Vector3[] Drops={new Vector3(-48,15,153),new Vector3(-82,24,188)};
    const float RampStart=65, PlatformLength=8;
    const float ReturnDelay=1.85f, FadeDuration=.35f, StableDuration=.2f;
    Cinemachine.CinemachineBrain brain;
    Cinemachine.CinemachineFreeLook freeLook;
    string mouseX, mouseY;
    const float ReturnHold=ReturnDelay-FadeDuration;
    bool returning;
    bool recovering;
    float stableTime;
    Vector3 cameraPosition;
    Quaternion cameraRotation;
    float black;
    bool dead;
    int travelTo=-1;
    static readonly Color Gold = new Color(1,.68f,.15f), Mint = new Color(.17f,1,.78f);
    class Post
    {
        public Transform cloth;
        public Animation wave;
        public bool unlocked, inside, dirty;
        public float lift, wind, raisedOffset, restingOffset;
        public SkinnedMeshRenderer source;
        public Mesh fabric;
        public bool opening;
        public float waveRemaining;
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
    enum Corner { TopLeft, BottomLeft, TopRight, BottomRight }
    [SerializeField] Corner mapCorner=Corner.TopRight;
    [SerializeField,Range(160,320)] float mapDiameter=250;
    static readonly string[] Directions={"北","45°","东","135°","南","225°","西","315°"};
    static readonly string[] Corners={"左上","左下","右上","右下"};
    static readonly string[] Modes={"全览","北向上","朝向向上"};
    HorseRiderPreview riderPreview;
    Font hudFont;
    bool debugOpen, debugMoved;
    const float ButtonWidth=260, ButtonHeight=70;
    static float PanelWidth => Mathf.Min(740,Screen.width-12);
    static float PanelHeight => Mathf.Min(860,Screen.height-16);
    GUIStyle debugLabel, debugButton;
    Rect debugRect=new Rect(18,170,740,860);
    Vector2 debugScroll;
#if UNITY_EDITOR
    float runCap => Mathf.Min(runOverride,MaxForwardSpeed);
    float MaxForwardSpeed => horse.GetAttributeValue(horse.attributeSystem.SpeedForwardMaxLimit);
#endif
    float walkCap, runOverride=float.PositiveInfinity;
    bool walking;
    public MapMode MinimapMode { get => mapMode; set => mapMode=value; }
    public float MinimapZoom { get => mapZoom; set => mapZoom=Mathf.Clamp01(value); }
    [SerializeField] Shader radarShader;
    Material radar;
    readonly Vector4[] markers=new Vector4[32];
    [SerializeField] bool interpolateTail=true;
    UnityChan.SpringBone[] tail;
    Quaternion[] lastTail, currentTail;
    bool tailReady;
    bool mapOpen;
    Texture2D paper, playerMarker, finishMarker;

    enum MapSymbol { Checkpoint, Start, Finish, Player }
    [System.Serializable]
    class LegendEntry
    {
        public string label;
        public MapSymbol symbol;
        [Tooltip("指定后替代内置图标")] public Texture2D icon;
    }
    [SerializeField, InspectorName("地图图例")] LegendEntry[] mapLegend =
    {
        new LegendEntry { label="你", symbol=MapSymbol.Player },
        new LegendEntry { label="检查点", symbol=MapSymbol.Checkpoint },
        new LegendEntry { label="起点", symbol=MapSymbol.Start },
        new LegendEntry { label="终点", symbol=MapSymbol.Finish }
    };
    static readonly Color StartInk=new Color(.05f,.34f,.24f), FinishInk=new Color(.52f,.045f,.055f);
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
        horse.BeforeStateTick+=ResolveFallBeforeInput;
        riderPreview=FindObjectOfType<HorseRiderPreview>();
        hudFont=Font.CreateDynamicFontFromOSFont(new[]{"Microsoft YaHei","PingFang SC","Noto Sans CJK SC","SimHei","Arial"},16);
        brain=FindObjectOfType<Cinemachine.CinemachineBrain>();
        var springs=horse.GetComponentInChildren<UnityChan.SpringManager>();
        if(springs)
        {
            tail=springs.springBones;
            lastTail=new Quaternion[tail.Length];
            currentTail=new Quaternion[tail.Length];
        }
        radar=new Material(radarShader);
        radar.SetVector("_Oval",new Vector4(Oval.Radius,Oval.South,Oval.North,Oval.HalfWidth));
        initialMax=MaxHP;
        horse.EnsureSpeedReferences();
        walkCap=horse.InitialWalkSpeed;
        var yellow=Paint(Gold,true);
        // Both lanes run north inside the infield, clear of the racing surface.
        var ramp=Paint(new Color(.68f,.43f,.22f));
        BuildRamp(Drops[0],ramp,yellow);
        BuildRamp(Drops[1],ramp,Paint(new Color(.9f,.22f,.08f)));
        for(int side=-1;side<=1;side+=2)
            Box("Gate",new Vector3(side*Gate,2,finish),new Vector3(.18f,4,.18f),yellow);
        var green=Paint(Mint,true);
        var red=Paint(new Color(.95f,.06f,.05f),true);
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
        playerMarker=MakePlayerMarker();
        finishMarker=MakeFinishMarker();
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
            post.wave.wrapMode=WrapMode.Loop;
            post.wave.Stop();
        }
        Begin();
    }

    void BuildRamp(Vector3 lip,Material surface,Material edge)
    {
        float x=lip.x, rise=lip.y, run=lip.z-PlatformLength-RampStart;
        float angle=-Mathf.Atan(rise/run)*Mathf.Rad2Deg;
        var rotation=Quaternion.Euler(angle,0,0);
        Vector3 mid=new Vector3(x,rise/2,RampStart+run/2);
        Box($"Drop {rise} m",mid-rotation*Vector3.up,new Vector3(7,2,Mathf.Sqrt(run*run+rise*rise)),surface,16).rotation=rotation;
        float end=lip.z-PlatformLength/2;
        Box("Drop platform",new Vector3(x,rise-1,end),new Vector3(7,2,PlatformLength),surface,16);
        Box("Drop edge",new Vector3(x,rise+.015f,lip.z-.4f),new Vector3(7,.03f,.7f),edge);
    }

    void Begin()
    {
        walking=false;
        horse.ForwardSpeedCap=runOverride;
        RestoreCamera();
        racing=finished=dead=false;
        black=0;
        travelTo=-1;
        level=1;
        spawn=-1;
        returning=false;
        elapsed=hold=noticeUntil=0;
        horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.HealthMaxLimit,initialMax);
        foreach(var p in posts)
        {
            p.wave.Stop();
            p.inside=p.unlocked=false;
            p.wind=p.lift=0;
            p.waveRemaining=0;
            p.opening=p.dirty=false;
            p.Pose(settle);
            // Suspend the lowest fold 20 cm above the base, including after a restart.
            p.restingOffset=.2f/flagSize-p.fabric.bounds.min.y;
            p.cloth.localPosition=Vector3.up*p.restingOffset;
        }
        tape.gameObject.SetActive(true);
        startRing.SetActive(true);
        Respawn();
        mapOpen=false;
        start=Time.time+3;
    }

    void Respawn(bool transition=false)
    {
        tailReady=false;
        previous=(spawn<0?Vector3.zero:Point(spawn))+Vector3.up*.08f;
        horse.kcc.SetPositionAndRotation(previous,Oval.Facing(previous));
        horse.StopForRaceReset(false);
        returning=dead=mapOpen=false;
        travelTo=-1;
        airborne=false;
        groundHeight=previous.y;
        hold=0;
        Heal();
        if(!transition) return;

        black=1;
        recovering=true;
        stableTime=0;
        horse.InputReader.enabled=false;
        if(!brain) return;
        // Discard the old follow damping while black, including the three FreeLook rigs.
        freeLook=brain.ActiveVirtualCamera as Cinemachine.CinemachineFreeLook;
        if(freeLook)
        {
            mouseX=freeLook.m_XAxis.m_InputAxisName;
            mouseY=freeLook.m_YAxis.m_InputAxisName;
            freeLook.m_XAxis.m_InputAxisName=freeLook.m_YAxis.m_InputAxisName="";
            freeLook.m_XAxis.Reset();
            freeLook.m_YAxis.Reset();
            freeLook.PreviousStateIsValid=false;
        }
        cameraPosition=brain.transform.position;
        cameraRotation=brain.transform.rotation;
    }

    void FinishRecovery()
    {
        if(freeLook)
        {
            freeLook.m_XAxis.m_InputAxisName=mouseX;
            freeLook.m_YAxis.m_InputAxisName=mouseY;
            freeLook=null;
        }
        if(horse) horse.InputReader.enabled=true;
        recovering=false;
        black=0;
    }

    void UpdateRecovery()
    {
        // Measure the output camera against a fixed pose so slow drift also restarts the wait.
        if(stableTime<StableDuration && brain && brain.isActiveAndEnabled)
        {
            var view=brain.transform;
            if(brain.IsBlending || (view.position-cameraPosition).sqrMagnitude>.02f*.02f ||
               Quaternion.Angle(view.rotation,cameraRotation)>.15f)
            {
                cameraPosition=view.position;
                cameraRotation=view.rotation;
                stableTime=0;
                return;
            }
        }
        stableTime+=Mathf.Min(Time.deltaTime,.05f);
        black=1-Mathf.SmoothStep(0,1,(stableTime-StableDuration)/FadeDuration);
        if(black<=0) FinishRecovery();
    }

    void Travel(int index)
    {
        if(!racing || dead || travelTo>=0 || !posts[index].unlocked) return;
        travelTo=index;
        hold=0;
        mapOpen=false;
        horse.InputReader.enabled=false;
    }

    void Die()
    {
        if(dead) return;
        dead=true;
        hold=0;
        mapOpen=false;
        travelTo=-1;
        horse.StopForRaceReset(true);
    }

    void Update()
    {
        if(finished)
        {
            if(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Begin();
            return;
        }
        if(racing) elapsed=Time.time-start;
        if(recovering) return;
        if(!returning && !dead && HP<=0) Die();
        if(returning || dead || travelTo>=0)
        {
            hold+=Time.deltaTime;
            float delay=dead || returning ? ReturnDelay : FadeDuration;
            black=Mathf.SmoothStep(0,1,(hold-delay+FadeDuration)/FadeDuration);
            if(hold>=delay)
            {
                if(travelTo>=0) spawn=travelTo;
                bool manual=returning;
                Respawn(true);
                Message(spawn<0 ? "Back at start" : manual ? "Returned to camp" : $"Camp {spawn+1}");
            }
            return;
        }
        black=Mathf.MoveTowards(black,0,Time.deltaTime/FadeDuration);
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
            if(Input.GetKeyDown(KeyCode.R)) hold=Time.deltaTime;
            else if(!Input.GetKey(KeyCode.R)) hold=0;
            else if(hold>0) hold+=Time.deltaTime;
            // Commit once the ring fills. Releasing R cannot cancel the fade.
            if(hold>=ReturnHold)
            {
                returning=true;
                mapOpen=false;
                horse.InputReader.enabled=false;
                return;
            }
        }
        for(int i=0;i<posts.Length;i++)
        {
            var p=posts[i];
            if(!p.unlocked) continue;
            if(p.waveRemaining<=0 && !p.inside && p.wind<=0) continue;
            p.lift=Mathf.MoveTowards(p.lift,1,Time.deltaTime/.85f);
            bool blowing=p.opening=(p.inside || p.waveRemaining>0) && p.lift>=1;
            if(blowing && !p.wave.isPlaying) p.wave.Play();
            // Lift and unfurl time do not count towards the fully waving interval.
            if(p.wind>=1) p.waveRemaining=Mathf.Max(0,p.waveRemaining-Time.deltaTime);
            p.wind=Mathf.MoveTowards(p.wind,blowing?1:0,Time.deltaTime/(blowing ? unfurl.length : settle.length));
            if(!blowing && p.wind==0 && p.wave.isPlaying) p.wave.Stop();
            p.dirty=true;
        }
    }

    // SpringManager solves at order 0. Keep physics poses separate from rendered poses.
    void LateUpdate()
    {
        if(recovering) UpdateRecovery();
        foreach(var p in posts)
            if(p.dirty && p.unlocked) { p.Pose(p.opening ? unfurl : settle); p.dirty=false; }
        if(!tailReady || !interpolateTail) return;
        float t=Mathf.Clamp01((Time.time-Time.fixedTime)/Time.fixedDeltaTime);
        for(int i=0;i<tail.Length;i++)
            tail[i].transform.localRotation=Quaternion.Slerp(lastTail[i],currentTail[i],t);
    }

    // Clip the movement segment to the cylinder height before testing its nearest point in XZ.
    static bool CrossesCamp(Vector3 from,Vector3 to,float r)
    {
        const float bottom=-.5f; // The grounded motor pivot sits slightly below the track.
        if(Mathf.Max(from.y,to.y)<bottom || Mathf.Min(from.y,to.y)>CampHeight) return false;
        Vector3 step=to-from;
        float first=0, last=1;
        if(step.y!=0)
        {
            float a=(bottom-from.y)/step.y, b=(CampHeight-from.y)/step.y;
            first=Mathf.Max(0,Mathf.Min(a,b));
            last=Mathf.Min(1,Mathf.Max(a,b));
        }
        float lengthSq=step.x*step.x+step.z*step.z;
        float t=lengthSq>0 ? Mathf.Clamp(-(from.x*step.x+from.z*step.z)/lengthSq,first,last) : first;
        float x=from.x+t*step.x, z=from.z+t*step.z;
        return x*x+z*z<=r*r;
    }

    bool RecordCamps(Vector3 pos)
    {
        bool entered=false;
        for(int i=0;i<posts.Length;i++)
        {
            var p=posts[i];
            Vector3 center=Point(i), delta=pos-center;
            bool wasInside=p.inside;
            p.inside=CrossesCamp(delta,delta,radius+(wasInside ? .35f : 0f));
            if(wasInside || (!p.inside && !CrossesCamp(previous-center,delta,radius))) continue;
            p.waveRemaining=MinimumWaveTime;
            spawn=i;
            entered=true;
            if(!p.unlocked)
            {
                p.unlocked=true;
                level++;
                horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.HealthMaxLimit,initialMax+10*(level-1));
                Message($"Camp {i+1} unlocked   /   Level {level}");
            }
        }
        return entered;
    }

    void ResolveFallBeforeInput()
    {
        if(!isActiveAndEnabled || !racing || finished || returning || dead || travelTo>=0 || recovering) return;
        var pos=horse.kcc.TransientPosition;
        if(HP<=0 || pos.y < -6) { Die(); return; }
        // Save the crossing before impact, but only heal survivors.
        int oldLevel=level;
        bool entered=RecordCamps(pos);
        // A steep-slope brush can slow the fall without starting a new drop.
        if(!horse.IsStableGrounded)
        {
            if(!airborne) { air=fallSpeed=0; airborne=true; }
            air+=Time.fixedDeltaTime;
            // Keep the last airborne sample before KCC removes the impact velocity.
            fallSpeed=Mathf.Max(0,-horse.VerticalSpeedBeforeSweep);
        }
        else if(airborne)
        {
            airborne=false;
            float drop=groundHeight-pos.y;
            float gravity=Mathf.Abs(Physics.gravity.y)*horse.RigScale;
            float impactHeight=fallSpeed*fallSpeed/(2*Mathf.Max(.01f,gravity));
            // Require both a substantial drop and a hard landing. Walking down a slope is safe.
            const float safeDrop=8.5f;
            float severity=Mathf.Min(drop,impactHeight)-safeDrop;
            if(air>.35f && severity>0)
            {
                int damage=Mathf.CeilToInt(severity*10);
                horse.attributeSystem.SetAttributeBaseValue(horse.attributeSystem.Health,Mathf.Max(0,HP-damage));
                Message("Fall  -"+damage+" HP");
                if(HP<=0) { Die(); return; }
            }
        }

        if(entered)
        {
            Heal();
            if(level==oldLevel) Message("Health restored");
        }
        if(!airborne) groundHeight=pos.y;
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
        if(returning || dead || travelTo>=0 || recovering) return;
        if(HP<=0 || pos.y < -6) { Die(); return; }
        if(!racing)
        {
            previous=pos;
            if(horse.IsStableGrounded) groundHeight=pos.y;
            return;
        }
        if((previous.z<finish && pos.z>=finish) || (previous.z>finish && pos.z<=finish))
        {
            float t=(finish-previous.z)/(pos.z-previous.z);
            if(Mathf.Abs(Mathf.Lerp(previous.x,pos.x,t))<=Gate)
            {
                finished=true;
                // Keep rendering the last camera pose while the horse coasts.
                frozenBrain=brain;
                if(frozenBrain && frozenBrain.enabled) frozenBrain.enabled=false;
                else frozenBrain=null;
                racing=false;
                mapOpen=false;
                horse.InputReader.enabled=false;
                horse.SetTurnInput(0);
                elapsed=Mathf.Max(0,Time.fixedTime-start-(1-t)*Time.fixedDeltaTime);
                tape.gameObject.SetActive(false);
            }
        }
        previous=pos;
    }

    static void Fill(Rect rect,Color color)
    {
        GUI.color=color;
        GUI.DrawTexture(rect,Texture2D.whiteTexture);
        GUI.color=Color.white;
    }

    static Texture2D MakePlayerMarker()
    {
        // Rasterize at 4x once to keep the narrow tip smooth during rotation.
        var icon=new Texture2D(88,136,TextureFormat.RGBA32,true) { wrapMode=TextureWrapMode.Clamp };
        for(int y=0;y<icon.height;y++)
        for(int x=0;x<icon.width;x++)
        {
            float down=(icon.height-y-.5f)/4f;
            float edge=Mathf.Min(33f-down,(down-1f)*.30f-Mathf.Abs((x+.5f)/4f-11f));
            Color pixel=edge<1f ? new Color(.055f,.075f,.10f) : Color.white;
            pixel.a=Mathf.Clamp01(edge*4f+.5f);
            icon.SetPixel(x,y,pixel);
        }
        icon.Apply(true,true);
        return icon;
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
            float shade=.94f+.075f*grain+.03f*(float)rng.NextDouble()
                -.18f*Mathf.Exp(-edge/9f);
            pixels[y*256+x]=new Color(1f,.954f,.83f)*shade;
        }
        tex.SetPixels32(pixels);
        tex.Apply(false,true);
        return tex;
    }

    static Rect FlagHit(Vector2 at) => new Rect(at.x-12,at.y-23,32,35);

    void DrawRadar(Rect rect,Vector2 focus,float zoom,float angle,bool fullMap)
    {
        if(Event.current.type!=EventType.Repaint) return;
        float a=angle*Mathf.Deg2Rad;
        float cos=Mathf.Cos(a), sin=Mathf.Sin(a);
        radar.SetVector("_View",new Vector4(focus.x,focus.y,cos/zoom,sin/zoom));
        radar.SetVector("_Viewport",new Vector4(rect.width,rect.height,fullMap?1:0,0));
        Vector2 finishDelta=(new Vector2(0,finish)-focus)*zoom;
        radar.SetVector("_Course",new Vector4(cos*finishDelta.x-sin*finishDelta.y,
            sin*finishDelta.x+cos*finishDelta.y,0,zoom));
        int count=Mathf.Min(posts.Length,markers.Length);
        for(int i=0;i<count;i++)
        {
            Vector2 delta=(checkpoints[i]-focus)*zoom;
            markers[i]=new Vector4(cos*delta.x-sin*delta.y,sin*delta.x+cos*delta.y,posts[i].unlocked?1:0,0);
        }
        radar.SetInt("_Count",count);
        radar.SetVectorArray("_Markers",markers);
        if(fullMap)
        {
            Vector3 dir=horse.transform.forward;
            radar.SetVector("_Heading",new Vector4(dir.x,dir.z,0,0).normalized);
        }
        Graphics.DrawTexture(rect,fullMap?paper:Texture2D.whiteTexture,radar);
    }

    static Texture2D MakeFinishMarker()
    {
        // Bake the diagonals once so clipped GUI groups need no pivot transforms.
        var icon=new Texture2D(64,64,TextureFormat.RGBA32,true) { wrapMode=TextureWrapMode.Clamp };
        for(int y=0;y<64;y++)
        for(int x=0;x<64;x++)
        {
            float a=Mathf.Abs(x-31.5f), b=Mathf.Abs(y-31.5f);
            float edge=Mathf.Max(Mathf.Abs(a-b)-8f,a+b-40f);
            Color pixel=Color.Lerp(FinishInk,Color.white,Mathf.Clamp01(edge));
            pixel=Color.Lerp(pixel,Color.black,Mathf.Clamp01(edge-5f));
            pixel.a=Mathf.Clamp01(10f-edge);
            icon.SetPixel(x,y,pixel);
        }
        icon.Apply(true,true);
        return icon;
    }

    // Only positions use the reference resolution. Rasterize glyphs at their final pixel size.
    static Rect Pixels(Rect rect,float scale) => Rect.MinMaxRect(
        Mathf.Round(rect.xMin*scale),Mathf.Round(rect.yMin*scale),
        Mathf.Round(rect.xMax*scale),Mathf.Round(rect.yMax*scale));

    static void HudLabel(Rect rect,string text,GUIStyle style,bool atlas=false)
    {
        if(Event.current.type!=EventType.Repaint) return;
        var matrix=GUI.matrix;
        float scale=matrix.m00;
        int size=style.fontSize;
        GUI.matrix=Matrix4x4.identity;
        style.fontSize=Mathf.Max(1,Mathf.RoundToInt(size*scale));
        var bounds=Pixels(rect,scale);
        if(atlas) AtlasText(bounds,text,style);
        else GUI.Label(bounds,text,style);
        style.fontSize=size;
        GUI.matrix=matrix;
    }

    static void AtlasText(Rect bounds,string text,GUIStyle style)
    {
        if(Event.current.type!=EventType.Repaint) return;
        var original=style.normal.textColor;
        // Explicitly draw the normal state so Unity's default hover tint cannot wash out the text.
        if(GUI.enabled && bounds.Contains(Event.current.mousePosition))
        {
            int edge=Mathf.Max(1,Mathf.RoundToInt(style.fontSize/14f));
            style.normal.textColor=Color.white;
            for(int x=-1;x<=1;x++)
            for(int y=-1;y<=1;y++)
            {
                if(x==0 && y==0) continue;
                var outline=bounds;
                outline.position+=new Vector2(x*edge,y*edge);
                style.Draw(outline,text,false,false,false,false);
            }
        }
        style.normal.textColor=Color.black;
        style.Draw(bounds,text,false,false,false,false);
        style.normal.textColor=original;
    }

    void DrawSymbol(Vector2 at,MapSymbol symbol,GUIStyle style,float scale)
    {
        Rect Local(float x,float y,float w,float h) =>
            Pixels(new Rect(at.x/scale+x,at.y/scale+y,w,h),scale);
        var box=Local(-12,-12,24,24);
        switch(symbol)
        {
            case MapSymbol.Player:
                GUI.DrawTexture(Local(-9,-14,18,28),playerMarker);
                break;
            case MapSymbol.Checkpoint:
                Fill(Local(-13,-10,26,20),Color.black);
                for(int row=0;row<3;row++)
                for(int col=row%2;col<4;col+=2)
                    Fill(Local(-12+col*6,-9+row*6,6,6),Color.white);
                break;
            case MapSymbol.Start:
                Fill(box,StartInk);
                var color=style.normal.textColor;
                var alignment=style.alignment;
                style.normal.textColor=Color.white;
                style.alignment=TextAnchor.MiddleCenter;
                GUI.Label(box,"S",style);
                style.normal.textColor=color;
                style.alignment=alignment;
                break;
            case MapSymbol.Finish:
                GUI.DrawTexture(box,finishMarker);
                break;
        }
    }

    void DrawLegend(Rect area,GUIStyle style,Color ink)
    {
        // Existing scenes and hot-reloaded components can retain the old three rows.
        bool hasPlayer=false;
        foreach(var item in mapLegend)
            if(item.symbol==MapSymbol.Player) { hasPlayer=true; break; }
        var matrix=GUI.matrix;
        float scale=matrix.m00;
        int originalSize=style.fontSize;
        int Px(float units)=>Mathf.Max(1,Mathf.RoundToInt(units*scale));
        GUI.matrix=Matrix4x4.identity;
        style.fontSize=Px(originalSize);
        GUILayout.BeginArea(Pixels(area,scale));
        GUILayout.FlexibleSpace();
        GUILayout.BeginVertical();
        var title=GUILayoutUtility.GetRect(0,Px(32),GUILayout.ExpandWidth(true),GUILayout.Height(Px(32)));
        AtlasText(title,"图例",style);
        GUILayout.Space(Px(4));
        Fill(GUILayoutUtility.GetRect(0,Px(1),GUILayout.ExpandWidth(true)),ink);
        GUILayout.Space(Px(6));
        void Row(string label,MapSymbol symbol,Texture2D icon)
        {
            GUILayout.BeginHorizontal();
            // Keep the icon column independent of the label length.
            var slot=GUILayoutUtility.GetRect(Px(28),Px(34),GUILayout.Width(Px(28)),GUILayout.Height(Px(34)));
            GUILayout.Space(Px(8));
            var caption=GUILayoutUtility.GetRect(0,Px(34),GUILayout.Height(Px(34)),GUILayout.ExpandWidth(true));
            AtlasText(caption,label,style);
            GUILayout.EndHorizontal();
            if(Event.current.type!=EventType.Repaint) return;
            if(icon) GUI.DrawTexture(Pixels(new Rect(slot.center.x/scale-13,slot.center.y/scale-13,26,26),scale),icon,ScaleMode.ScaleToFit);
            else DrawSymbol(slot.center,symbol,style,scale);
        }
        if(!hasPlayer) Row("你",MapSymbol.Player,null);
        foreach(var entry in mapLegend) Row(entry.label,entry.symbol,entry.icon);
        GUILayout.EndVertical();
        GUILayout.EndArea();
        style.fontSize=originalSize;
        GUI.matrix=matrix;
    }

    void DrawHeading(float width,GUIStyle style)
    {
        if(Event.current.type!=EventType.Repaint) return;
        float yaw=horse.transform.eulerAngles.y;
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        // Keep the graduations continuous through north.
        var shadow=new Color(0,0,0,.72f);
        Fill(new Rect(width/2-151,49,302,1),shadow);
        int first=Mathf.CeilToInt((yaw-67)/5);
        int last=Mathf.FloorToInt((yaw+67)/5);
        for(int step=first;step<=last;step++)
        {
            float delta=step*5-yaw;
            float tickX=width/2+delta*2.25f;
            bool major=step%9==0;
            float length=major?12:step%3==0?8:4;
            float thickness=major?2:1;
            var color=Color.white;
            color.a*=Mathf.Clamp01((67-Mathf.Abs(delta))/10);
            var shade=shadow;
            shade.a*=color.a;
            Fill(new Rect(tickX-thickness/2,49,thickness+1,length+1),shade);
            Fill(new Rect(tickX-thickness/2,48,thickness,length),color);
            if(!major) continue;
            string heading=Directions[(step/9+8)%8];
            style.normal.textColor=shade;
            HudLabel(new Rect(tickX-21,23,44,26),heading,style);
            style.normal.textColor=color;
            HudLabel(new Rect(tickX-22,22,44,26),heading,style);
        }
        Fill(new Rect(width/2-151,48,302,1),Color.white);
        Fill(new Rect(width/2-2,62,4,9),shadow);
        Fill(new Rect(width/2-1,62,2,8),Gold);
    }

    void DrawMap(float width,float height,Vector3 pos,GUIStyle style,bool fullMap)
    {
        float yaw=horse.transform.eulerAngles.y;
        bool overview=fullMap || mapMode==MapMode.Overview;
        bool rotate=!fullMap && mapMode==MapMode.HeadingUp;
        var brown=new Color(.24f,.13f,.07f);
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        bool left=mapCorner==Corner.TopLeft || mapCorner==Corner.BottomLeft;
        bool atTop=mapCorner==Corner.TopLeft || mapCorner==Corner.TopRight;
        // Leave room for the live HUD without changing the track's aspect ratio.
        float gutter=Mathf.Max(270,mapDiameter+50);
        float w=fullMap?Mathf.Min(1024,width-2*gutter):mapDiameter;
        float h=fullMap?Mathf.Min(600,height-160):mapDiameter;
        float x=fullMap?width/2:left?28+w/2:width-28-w/2;
        float y=fullMap?height/2:atTop?46+h/2:height-46-h/2;
        if(fullMap)
        {
            for(int sign=-1;sign<=1;sign+=2)
            {
                float edge=x+sign*w/2;
                Fill(new Rect(edge-14,y-h/2-18,28,h+36),brown);
                GUI.DrawTexture(new Rect(edge-11,y-h/2-10,22,h+20),paper);
            }
        }
        style.normal.textColor=fullMap?brown:Color.white;
        var matrix=GUI.matrix;
        var viewport=new Rect(x-w/2,y-h/2,w,h);
        var center=new Vector2(w/2,h/2);
        const float span=Oval.North-Oval.South+2*(Oval.Radius+Oval.HalfWidth);
        float fit=mapDiameter*.824f/span;
        float zoom=fullMap?(h-74)/span:overview?fit:fit*Mathf.Pow(8,mapZoom);
        Vector2 rider=new Vector2(pos.x,pos.z);
        Vector2 focus=new Vector2(-Oval.Radius,(Oval.South+Oval.North)/2);
        if(!overview) focus=rider+Vector2.ClampMagnitude(focus-rider,mapDiameter*.412f/zoom*Mathf.Clamp01(1-mapZoom*2));
        Vector2 Map(float east,float north)=>center+new Vector2(east-focus.x,focus.y-north)*zoom;
        Vector2 startBadge=Map(0,0)+new Vector2(78,-20);
        Vector2 finishBadge=Map(0,finish);
        if(fullMap && Event.current.type==EventType.Repaint)
        {
            Vector4 hover=Vector4.zero;
            if(GUI.enabled)
            {
                Vector2 mouse=Event.current.mousePosition-viewport.position;
                Vector2 point=Map(pos.x,pos.z);
                float nearest=(mouse-point).sqrMagnitude;
                if(nearest>20*20) nearest=float.PositiveInfinity;
                void Test(Vector2 at)
                {
                    float distance=(mouse-at).sqrMagnitude;
                    if(distance>16*16 || distance>=nearest) return;
                    nearest=distance;
                    point=at;
                }
                Test(startBadge);
                Test(finishBadge);
                for(int i=0;i<posts.Length;i++)
                {
                    Vector2 flag=Map(checkpoints[i].x,checkpoints[i].y);
                    if(!FlagHit(flag).Contains(mouse)) continue;
                    point=flag+new Vector2(7,-8);
                    nearest=0;
                    break;
                }
                if(!float.IsInfinity(nearest)) hover=new Vector4(point.x-center.x,center.y-point.y,1,0);
            }
            radar.SetVector("_Hover",hover);
        }
        DrawRadar(viewport,focus,zoom,rotate?yaw:0,fullMap);
        if(fullMap)
        {
            foreach(var ramp in Drops)
            {
                var top=Map(ramp.x,ramp.z)+viewport.position;
                var bottom=Map(ramp.x,RampStart)+viewport.position;
                Fill(new Rect(top.x-4,top.y,8,bottom.y-top.y),ramp.y>20 ? Color.red : Gold);
                HudLabel(new Rect(top.x-22,top.y-24,44,22),$"{ramp.y}m",style,atlas:true);
            }
        }
        // Draw the rider in HUD space, independently of the terrain rotation.
        Vector2 offset=Map(pos.x,pos.z)-center;
        if(rotate) offset=Quaternion.Euler(0,0,-yaw)*offset;
        Vector2 player=viewport.center+offset;
        Vector3 forward=horse.transform.forward;
        float angle=rotate ? 0 : Mathf.Atan2(forward.x,forward.z)*Mathf.Rad2Deg;
        if(fullMap)
        {
            var startPoint=Map(0,0)+viewport.position;
            float elbow=startPoint.x+42;
            Fill(new Rect(startPoint.x,startPoint.y-1,43,2),StartInk);
            Fill(new Rect(elbow-1,startPoint.y-20,2,20),StartInk);
            Fill(new Rect(elbow-1,startPoint.y-21,24,2),StartInk);
            float pixelScale=matrix.m00;
            GUI.matrix=Matrix4x4.identity;
            style.fontSize=Mathf.Max(1,Mathf.RoundToInt(16*pixelScale));
            DrawSymbol((startBadge+viewport.position)*pixelScale,MapSymbol.Start,style,pixelScale);
            DrawSymbol((finishBadge+viewport.position)*pixelScale,MapSymbol.Finish,style,pixelScale);
            GUI.matrix=matrix;
            float key=viewport.x+64, foot=viewport.yMax;
            style.alignment=TextAnchor.MiddleLeft;
            style.fontSize=26;
            HudLabel(new Rect(key-14,viewport.y+38,260,42),"椭圆赛马场",style,atlas:true);
            Fill(new Rect(key-12,viewport.y+86,165,2),brown);
            style.fontSize=17;
            DrawLegend(new Rect(key-14,viewport.y+108,Mathf.Min(165,w/2-148),viewport.height-154),style,brown);
            style.alignment=TextAnchor.MiddleCenter;
            // On narrow sheets the lower-right corner contains the finish marker.
            var close=new Rect(viewport.xMax-200,w<640?viewport.center.y+36:foot-72,170,44);

            void Keycap(float offset,float size,string keyName)
            {
                var cap=new Rect(close.x+offset,close.y+6,size,32);
                Fill(cap,brown);
                Fill(new Rect(cap.x+2,cap.y+2,size-4,26),new Color(1f,.91f,.71f));
                HudLabel(new Rect(cap.x,cap.y,size,28),keyName,style,atlas:true);
            }
            Keycap(8,34,"M");
            HudLabel(new Rect(close.x+42,close.y+6,20,28),"/",style,atlas:true);
            Keycap(62,48,"Esc");
            HudLabel(new Rect(close.x+116,close.y,50,44),"收起",style,atlas:true);
            if(GUI.Button(close,GUIContent.none,GUIStyle.none))
            {
                mapOpen=false;
                return;
            }
        }
        GUI.matrix=matrix*Matrix4x4.Translate(player)*Matrix4x4.Rotate(Quaternion.Euler(0,0,angle));
        GUI.DrawTexture(new Rect(-11,-21,22,34),playerMarker);
        GUI.matrix=matrix;
        if(fullMap && racing)
        {
            for(int i=0;i<posts.Length;i++)
            {
                if(!posts[i].unlocked) continue;
                var at=Map(checkpoints[i].x,checkpoints[i].y)+viewport.position;
                var target=FlagHit(at);
                if(GUI.Button(target,GUIContent.none,GUIStyle.none)) Travel(i);
            }
        }
        if(!fullMap) return;
        style.fontSize=17;
        style.normal.textColor=brown;
        var compass=new Vector2(viewport.xMax-104,viewport.y+104);
        for(int i=0;i<4;i++)
        {
            float a=90*i*Mathf.Deg2Rad;
            var pt=compass+new Vector2(Mathf.Sin(a),-Mathf.Cos(a))*73;
            var label=new Rect(pt.x-22,pt.y-22,44,44);
            HudLabel(label,Directions[2*i],style,atlas:true);
        }
    }

    void OnGUI()
    {
        if(!horse || posts==null) return;
        if(!debugMoved && !debugOpen)
        {
            float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
            debugRect.x=mapCorner==Corner.TopLeft ? Screen.width-334*scale : 24*scale;
            debugRect.y=146*scale;
        }
        debugRect.size=new Vector2(PanelWidth,PanelHeight);
        debugRect.x=Mathf.Clamp(debugRect.x,0,Mathf.Max(0,Screen.width-(debugOpen?debugRect.width:ButtonWidth)));
        debugRect.y=Mathf.Clamp(debugRect.y,0,Mathf.Max(0,Screen.height-(debugOpen?debugRect.height:ButtonHeight)));
        // Keep clicks over the floating panel out of the map's travel buttons.
        Rect hit=debugOpen?debugRect:DebugButton;
        bool enabled=GUI.enabled;
        if(hit.Contains(Event.current.mousePosition)) GUI.enabled=false;
        DrawHud();
        GUI.enabled=enabled;
        if(black>0 && Event.current.type==EventType.Repaint)
        {
            GUI.depth=-1000;
            Fill(new Rect(0,0,Screen.width,Screen.height),new Color(0,0,0,black));
            GUI.depth=0;
        }
        DrawDebug();
    }

    Rect DebugButton => new Rect(debugRect.x,debugRect.y,ButtonWidth,ButtonHeight);

    void DrawDebug()
    {
        int depth=GUI.depth;
        GUI.depth=-2000;

        int size=Mathf.Clamp(Mathf.RoundToInt(Screen.height/40f),28,42);
        if(debugLabel==null || debugLabel.fontSize!=size)
        {
            debugLabel=new GUIStyle(GUI.skin.label){font=hudFont,fontSize=size,fontStyle=FontStyle.Bold};
            debugLabel.normal.textColor=Color.white;
            debugButton=new GUIStyle(GUI.skin.button){font=hudFont,fontSize=size,fontStyle=FontStyle.Bold};
            debugButton.normal.textColor=Color.white;
        }
        if(debugOpen)
        {
            Vector2 before=debugRect.position;
            debugRect=GUILayout.Window(GetInstanceID(),debugRect,DebugWindow,"",
                GUIStyle.none,GUILayout.Width(PanelWidth),GUILayout.Height(PanelHeight));
            if(debugRect.position!=before) debugMoved=true;
        }
        else if(GUI.Button(DebugButton,"调试面板  +",debugButton)) debugOpen=true;
        GUI.depth=depth;
    }

    void DebugWindow(int id)
    {
        Fill(new Rect(0,0,PanelWidth,PanelHeight),new Color(.055f,.075f,.10f,.99f));
        Fill(new Rect(0,0,PanelWidth,84),new Color(.12f,.17f,.21f));
        GUI.Label(new Rect(20,6,PanelWidth-110,72),"调试面板   /   拖动标题栏",debugLabel);
        if(GUI.Button(new Rect(PanelWidth-80,8,68,68),"-",debugButton)) debugOpen=false;
        GUILayout.Space(92);
        debugScroll=GUILayout.BeginScrollView(debugScroll,false,true,GUILayout.Height(PanelHeight-108));
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("小地图位置",debugLabel);
        mapCorner=(Corner)GUILayout.SelectionGrid((int)mapCorner,Corners,2,debugButton,GUILayout.Height(144));
        GUILayout.Label($"小地图直径    {mapDiameter:0}",debugLabel);
        mapDiameter=GUILayout.HorizontalSlider(mapDiameter,160,320);
        GUILayout.Space(6);
        MinimapMode=(MapMode)GUILayout.Toolbar((int)mapMode,Modes,debugButton,GUILayout.Height(72));
        if(mapMode!=MapMode.Overview)
        {
            GUILayout.Label($"地图缩放    {mapZoom:P0}",debugLabel);
            MinimapZoom=GUILayout.HorizontalSlider(mapZoom,0,1);
        }
        GUILayout.EndVertical();
#if UNITY_EDITOR
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label($"速度    {horse.horizontalSpeed:0.0} / {horse.EffectiveForwardCap:0.0} m/s    [Shift]",debugLabel);
        GUILayout.Label($"步行上限    {walkCap:0.0}",debugLabel);
        walkCap=GUILayout.HorizontalSlider(walkCap,.1f,Mathf.Max(walkCap,runCap));
        float max=MaxForwardSpeed;
        GUILayout.Label($"奔跑上限    {runCap:0.0}",debugLabel);
        if(max>walkCap)
        {
            float value=GUILayout.HorizontalSlider(runCap,walkCap,max);
            if(!Mathf.Approximately(value,runCap)) runOverride=value>=max?float.PositiveInfinity:value;
        }
        GUILayout.EndVertical();
#endif
        if(riderPreview)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.Label("骑手",debugLabel);
            riderPreview.DrawRiderOptions(debugButton);
            GUILayout.EndVertical();
        }
        GUILayout.EndScrollView();
        GUI.DragWindow(new Rect(0,0,PanelWidth-84,84));
    }

    [System.Serializable]
    class KeyHint
    {
        public string key, label;
        [System.NonSerialized] public int measuredSize;
        [System.NonSerialized] public string measuredKey;
        [System.NonSerialized] public float verticalOffset;
    }

    [SerializeField, InspectorName("左下角按键提示")] KeyHint[] keyHints =
    {
        new KeyHint { key="R", label="重生" },
        new KeyHint { key="M", label="地图" },
        new KeyHint { key="Shift", label="切换步态" },
        new KeyHint { key="Tab", label="切换UI布局" },
        new KeyHint { key="Esc", label="设置" }
    };

    static void DrawKeyName(Rect cap,KeyHint hint,GUIStyle style)
    {
        string key=hint.key;
        if(hint.measuredSize==style.fontSize && hint.measuredKey==key)
        {
            cap.y+=hint.verticalOffset;
            GUI.Label(cap,key,style);
            return;
        }
        // Center visible glyphs rather than the line box, which reserves descender space.
        var font=style.font;
        if(font && font.dynamic && font.fontSize>0 && !string.IsNullOrEmpty(key))
        {
            font.RequestCharactersInTexture(key,style.fontSize,style.fontStyle);
            int top=int.MinValue, bottom=int.MaxValue;
            foreach(char ch in key)
            {
                if(!font.GetCharacterInfo(ch,out var glyph,style.fontSize,style.fontStyle)) continue;
                top=Mathf.Max(top,glyph.maxY);
                bottom=Mathf.Min(bottom,glyph.minY);
            }
            if(top>bottom)
            {
                float baseline=(font.ascent-.5f*font.lineHeight)*style.fontSize/font.fontSize;
                hint.measuredSize=style.fontSize;
                hint.measuredKey=key;
                hint.verticalOffset=Mathf.Round(.5f*(top+bottom)-baseline);
                cap.y+=hint.verticalOffset;
            }
        }
        GUI.Label(cap,key,style);
    }

    void DrawKeyHints(float scale,GUIStyle style)
    {
        if(keyHints.Length==0) return;
        // Rasterize text at the display resolution instead of shrinking a 16px glyph.
        var matrix=GUI.matrix;
        GUI.matrix=Matrix4x4.identity;
        float size=Mathf.Max(scale,.60f);
        int Px(float value)=>Mathf.RoundToInt(value*size);
        int rowHeight=Px(46), width=Px(206), pad=Px(5);
        int height=rowHeight*keyHints.Length+2*pad;
        float x=Mathf.Round(24*scale), bottom=Screen.height-x;
        if(mapCorner==Corner.BottomLeft) bottom-=Mathf.Round((mapDiameter+36)*scale);
        var panel=new Rect(x-Px(12),bottom-height,width+Px(12),height);

        GUILayout.BeginArea(panel);
        GUILayout.BeginVertical();
        GUILayout.Space(pad);
        style.fontSize=Px(18);
        foreach(var hint in keyHints)
        {
            var row=GUILayoutUtility.GetRect(panel.width,rowHeight,GUILayout.Height(rowHeight));
            if(Event.current.type!=EventType.Repaint) continue;
            style.alignment=TextAnchor.MiddleCenter;
            float w=Mathf.Clamp(style.CalcSize(new GUIContent(hint.key)).x+Px(10),Px(28),Px(64));
            var cap=new Rect(row.x+Px(12),Mathf.Round(row.center.y-Px(13)),w,Px(26));
            if(hint.key=="R" && racing && !dead && travelTo<0 && hold>0f)
            {
                int radius=Px(25);
                var ring=new Rect(cap.center.x-radius,cap.center.y-radius,2*radius,2*radius);
                radar.SetVector("_Viewport",new Vector4(50,50,0,Mathf.Clamp01(hold/ReturnHold)));
                Graphics.DrawTexture(ring,Texture2D.whiteTexture,radar);
            }
            int border=Mathf.Max(1,Px(1));
            Fill(cap,Color.black);
            Fill(new Rect(cap.x+border,cap.y+border,cap.width-2*border,cap.height-2*border),new Color(1f,.96f,.86f));
            style.normal.textColor=Color.black;
            DrawKeyName(cap,hint,style);
            style.alignment=TextAnchor.MiddleLeft;
            var text=new Rect(row.x+Px(84),row.y,width-Px(72),rowHeight);
            int edge=Mathf.Max(1,Px(1));
            style.normal.textColor=new Color(0,0,0,.85f);
            for(int dx=-1;dx<=1;dx+=2)
            for(int dy=-1;dy<=1;dy+=2)
                GUI.Label(new Rect(text.x+dx*edge,text.y+dy*edge,text.width,text.height),hint.label,style);
            style.normal.textColor=Color.white;
            GUI.Label(text,hint.label,style);
        }
        GUILayout.EndVertical();
        GUILayout.EndArea();
        GUI.matrix=matrix;
    }
    void DrawHud()
    {
        float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
        GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        float width=Screen.width/scale;
        var style=new GUIStyle(GUI.skin.label){font=hudFont,fontSize=18,fontStyle=FontStyle.Bold,padding=new RectOffset()};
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
                HudLabel(new Rect(panel.x,panel.y+y,panel.width,size+14),label,style);
            }
            Row(15,18,Gold,"OVAL    /    FINISH");
            Row(46,46,Color.white,time);
            Row(112,17,Mint,$"LEVEL {level}       CAMPS {level-1} / {posts.Length}       HP {HP:0} / {MaxHP:0}");
            Fill(new Rect(panel.x+30,panel.y+158,panel.width-60,1),new Color(1,1,1,.25f));
            Row(171,16,Color.white,"ENTER    /    Race again");
            GUI.matrix=Matrix4x4.identity;
            return;
        }
        float height=Screen.height/scale;
        float infoX=mapCorner==Corner.TopLeft ? width-334 : 24;
        Rect Info(float x,float y,float w,float h)=>new Rect(infoX+x,24+y,w,h);
        Fill(Info(0,0,310,108),ink);
        HudLabel(Info(16,9,280,30),"OVAL   "+time,style);
        style.fontSize=15;
        style.alignment=TextAnchor.MiddleRight;
        HudLabel(Info(159,9,133,30),$"{(walking?"WALK":"RUN")}  {Mathf.Abs(horse.horizontalSpeed)*3.6f:0} km/h",style);
        style.fontSize=18;
        style.alignment=TextAnchor.MiddleLeft;
        HudLabel(Info(16,39,285,30),$"LV {level}     {level-1}/{posts.Length} camps",style);
        int next=-1;
        float nearest=float.PositiveInfinity;
        for(int i=0;i<posts.Length;i++)
        {
            if(posts[i].unlocked) continue;
            float d=Vector3.Distance(pos,Point(i));
            if(d<nearest) { next=i; nearest=d; }
        }
        float finishDistance=new Vector2(Mathf.Max(0,Mathf.Abs(pos.x)-Gate),finish-pos.z).magnitude;
        float distance=next<0?finishDistance:nearest;
        HudLabel(Info(16,69,280,30),(next<0?"Finish":$"Optional camp {next+1}")+$"    {distance:0} m",style);


        style.alignment=TextAnchor.MiddleCenter;
        string banner=dead?"Knocked out":travelTo>=0?"Travelling":
            !racing?$"START    {Mathf.CeilToInt(start-Time.time)}":
            Time.time<noticeUntil?notice:"";
        if(banner.Length>0)
        {
            var rect=new Rect(width/2-270,90,540,65);
            Fill(rect,ink);
            style.fontSize=24;
            HudLabel(rect,banner,style);
        }
        style.fontSize=16;
        var footer=new Rect(width/2-262,height-91,524,32);
        Fill(footer,ink);
        HudLabel(footer,$"Hold R to return     /     Camps optional     /     Finish {finishDistance:0} m",style);
        var bar=new Rect(width/2-200,height-51,400,28);
        Fill(bar,Color.black);
        Fill(new Rect(bar.x+3,bar.y+3,(bar.width-6)*Mathf.Clamp01(HP/Mathf.Max(1f,MaxHP)),bar.height-6),
            new Color(.08f,.66f,.23f));
        string hp=$"{HP:0}/{MaxHP:0}";
        style.normal.textColor=Color.black;
        HudLabel(new Rect(bar.x,bar.y+1,bar.width,bar.height),hp,style);
        style.normal.textColor=Color.white;
        HudLabel(bar,hp,style);
        DrawKeyHints(scale,style);
        DrawHeading(width,style);
        DrawMap(width,height,pos,style,fullMap:false);
        if(mapOpen)
        {
            Fill(new Rect(0,0,width,height),new Color(0,0,0,.68f));
            DrawMap(width,height,pos,style,fullMap:true);
        }
        GUI.matrix=Matrix4x4.identity;
    }

    void OnDisable()
    {
        if(recovering) FinishRecovery();
        if(horse) horse.ForwardSpeedCap=float.PositiveInfinity;
    }

    void OnDestroy()
    {
        if(horse) horse.BeforeStateTick-=ResolveFallBeforeInput;
        RestoreCamera();
        if(posts!=null) foreach(var p in posts) if(p != null) { Destroy(p.fabric); Destroy(p.foldPose); }
        if(hudFont) Destroy(hudFont);
        if(paper) Destroy(paper);
        if(playerMarker) Destroy(playerMarker);
        if(finishMarker) Destroy(finishMarker);
        if(radar) Destroy(radar);
        foreach(var mat in materials) Destroy(mat);
    }
}

