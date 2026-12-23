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
    const float RecoveryDuration=2.5f, FadeDuration=.35f, StableDuration=.2f;
    float recoveryStarted;
    Cinemachine.CinemachineBrain brain;
    Cinemachine.CinemachineFreeLook freeLook;
    string mouseX, mouseY;
    bool returning, holdingReturn;
    bool recovering;
    float stableTime;
    const float ReturnHold=1f, DeathAnimationTime=1.5f;
    int pendingTravel=-1;
    Vector3 cameraPosition;
    Quaternion cameraRotation;
    float black;
    bool dead;
    int travelTo=-1;
    // R remains interruptible until the hold completes.
    bool RespawnInProgress => returning || dead || travelTo>=0 || recovering;
    static readonly Color HealthGreen = new Color32(121,214,88,255);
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
    [SerializeField,Range(160,320)] float mapDiameter=210;
    [SerializeField] string courseName="椭圆赛马场";
    [SerializeField] Vector2 mapCenter=new Vector2(-65,140);
    [SerializeField] Vector2 mapSpan=new Vector2(320,470);
    [SerializeField] LayerMask mapLayers=~0;
    RenderTexture mapSurface;
    static readonly string[] Directions={"北","45°","东","135°","南","225°","西","315°"};
    static readonly string[] Corners={"左上","左下","右上","右下"};
    static readonly string[] Modes={"全览","北向上","朝向向上"};
    HorseRiderPreview riderPreview;
    [SerializeField] Font hudFont;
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
    static readonly string[] ShiftOptions={"按下切换","长按步行"};
    bool walking, holdToWalk, showFlagCount=true;
    public MapMode MinimapMode { get => mapMode; set => mapMode=value; }
    public float MinimapZoom { get => mapZoom; set => mapZoom=Mathf.Clamp01(value); }
    [SerializeField] Shader radarShader;
    [SerializeField] Texture2D walkIcon, runIcon;
    [SerializeField] Texture2D passiveSkillIcon, activeSkillIcon;
    Material radar;
    readonly Vector4[] markers=new Vector4[32];
    [SerializeField] bool interpolateTail=true;
    UnityChan.SpringBone[] tail;
    Quaternion[] lastTail, currentTail;
    bool tailReady;
    bool mapOpen;
    Texture2D playerMarker, finishMarker;
    const float PlayerMarkerScale=.8f;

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

    [SerializeField] Texture2D raceCursor;
    const string CursorKey="SBR.CursorPixels", LookKey="SBR.MouseLook";
    int cursorPixels;
    float lookSensitivity;
    Cinemachine.CinemachineFreeLook lookCamera;
    Vector2 defaultLookSpeed;

#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
    [System.Runtime.InteropServices.DllImport("advapi32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,ExactSpelling=true)]
    static extern int RegGetValueW(System.IntPtr root,string path,string name,uint flags,
        System.IntPtr type,out int value,ref int bytes);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern int GetSystemMetrics(int index);
#endif

    static int SystemCursorPixels()
    {
#if UNITY_STANDALONE_WIN || UNITY_EDITOR_WIN
        int bytes=4;
        var currentUser=new System.IntPtr(unchecked((int)0x80000001));
        if(RegGetValueW(currentUser,@"Control Panel\Cursors","CursorBaseSize",0x10,
            System.IntPtr.Zero,out int size,ref bytes)==0 && size>0) return size;
        int width=GetSystemMetrics(13); // SM_CXCURSOR
        if(width>0) return width;
#endif
        return 32;
    }

    void OnEnable()
    {
        cursorPixels=Mathf.Clamp(PlayerPrefs.HasKey(CursorKey)?PlayerPrefs.GetInt(CursorKey):SystemCursorPixels(),20,256);
        lookSensitivity=Mathf.Clamp(PlayerPrefs.GetFloat(LookKey,1),.1f,3f);
        previousCursorVisible=Cursor.visible;
        lookCamera=FindObjectOfType<Cinemachine.CinemachineFreeLook>();
        if(lookCamera)
        {
            defaultLookSpeed=new Vector2(lookCamera.m_XAxis.m_MaxSpeed,lookCamera.m_YAxis.m_MaxSpeed);
            ApplyLook(lookSensitivity);
        }
    }

    void ApplyLook(float multiplier)
    {
        if(!lookCamera) return;
        lookCamera.m_XAxis.m_MaxSpeed=defaultLookSpeed.x*multiplier;
        lookCamera.m_YAxis.m_MaxSpeed=defaultLookSpeed.y*multiplier;
    }

    bool previousCursorVisible;
    bool cursorHeld;
    float cursorDownAt=-1;
    bool windowFocused = true;

    bool HasGameFocus()
    {
        if(!windowFocused || !Application.isFocused) return false;
#if UNITY_EDITOR
        var view=UnityEditor.EditorWindow.focusedWindow;
        return view && view.GetType().Name=="GameView";
#else
        return true;
#endif
    }

    void DrawCursor()
    {
        if(!raceCursor || Event.current.type!=EventType.Repaint) return;
        if(!HasGameFocus())
        {
            if(Cursor.visible!=previousCursorVisible) Cursor.visible=previousCursorVisible;
            cursorHeld=false;
            cursorDownAt=-1;
            return;
        }
        var p=Event.current.mousePosition;
        bool inside=new Rect(0,0,Screen.width,Screen.height).Contains(p);
        if(Cursor.visible==inside) Cursor.visible=!inside;
        if(!inside) return;
        int depth=GUI.depth;
        GUI.depth=-3000;
        if(!Input.GetMouseButton(0)) cursorHeld=false;
        float age=Time.unscaledTime-cursorDownAt;
        float press=cursorHeld ? 1 : Mathf.Clamp01((.14f-age)/.09f);
        // Anchor the press animation at the index fingertip.
        // Compress toward the fingertip so even a held click stays on target.
        float scale=cursorPixels/233f;
        float sy=scale*(1-.065f*press);
        var rect=new Rect(Mathf.Round(p.x-15*scale),Mathf.Round(p.y-15*sy),256*scale,256*sy);
        var shadow=rect;
        shadow.position+=new Vector2(.7f,1.8f)*Mathf.Max(1,cursorPixels/48f)*(1-.75f*press);
        Color tint=GUI.color;
        GUI.color=new Color(.095f,.065f,.045f,.36f+.24f*press);
        GUI.DrawTexture(shadow,raceCursor);
        GUI.color=Color.Lerp(Color.white,new Color(.88f,.84f,.79f),press);
        GUI.DrawTexture(rect,raceCursor);
        GUI.color=tint;
        GUI.depth=depth;
    }

    void Start()
    {
        LayoutSettings(false);
        horse=FindObjectOfType<Horse>();
        horse.BeforeStateTick+=ResolveFallBeforeInput;
        riderPreview=FindObjectOfType<HorseRiderPreview>();
        brain=FindObjectOfType<Cinemachine.CinemachineBrain>();
        var springs=horse.GetComponentInChildren<UnityChan.SpringManager>();
        if(springs)
        {
            tail=springs.springBones;
            lastTail=new Quaternion[tail.Length];
            currentTail=new Quaternion[tail.Length];
        }
        radar=new Material(radarShader);
        radar.SetVector("_HealthGreen",HealthGreen);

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
        CaptureMap();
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
        holdingReturn=false;
        pendingTravel=-1;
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
        if(black>=1f && brain && brain.isActiveAndEnabled)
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
        // Camera settling overlaps the penalty. Both must allow the fade back in.
        float fadeTime=Mathf.Min(stableTime-StableDuration,
            Time.time-recoveryStarted-(RecoveryDuration-FadeDuration));
        black=1-Mathf.SmoothStep(0,1,fadeTime/FadeDuration);
        if(black<=0) FinishRecovery();
    }

    void Travel(int index)
    {
        if(!racing || RespawnInProgress || HP<=0 || !posts[index].unlocked) return;
        travelTo=index;
        pendingTravel=-1;
        mapOpen=false;
        horse.InputReader.enabled=false;
    }

    void Die()
    {
        if(RespawnInProgress) return;
        dead=true;
        pendingTravel=-1;
        recoveryStarted=Time.time;
        hold=0;
        mapOpen=false;
        horse.StopForRaceReset(true);
    }

    void Update()
    {
        string click=clickedHint;
        clickedHint=null;
        if(!Input.GetMouseButton(0) || RespawnInProgress || finished) heldHint=null;
        if(finished || RespawnInProgress) settingsOpen=false;
        if(finished)
        {
            if(Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Begin();
            return;
        }
        if(racing) elapsed=Time.time-start;
        if(recovering) return;
        if(!RespawnInProgress && HP<=0) Die();
        if(RespawnInProgress)
        {
            hold=Time.time-recoveryStarted;
            float delay=(dead ? DeathAnimationTime : ReturnHold)+FadeDuration;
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
        bool escape=click=="Esc" || Input.GetKeyDown(KeyCode.Escape);
        bool tab=click=="Tab" || Input.GetKeyDown(KeyCode.Tab);
        if(escape && mapOpen) mapOpen=false;
        else if((escape || tab) && editingHud)
        {
            LayoutSettings(!escape);
            editingHud=false;
            dragged=-1;
        }
        else if(escape) settingsOpen=!settingsOpen;
        else if(!settingsOpen && !editingHud)
        {
            if(!mapOpen && tab) editingHud=true;
            else if(click=="M" || Input.GetKeyDown(KeyCode.M)) mapOpen=!mapOpen;
        }
        if(settingsOpen || mapOpen || editingHud) heldHint=null;
        if(!mapOpen || !Input.GetMouseButton(0)) pendingTravel=-1;
        if(holdToWalk)
        {
            // Release the cap even when Shift is released in the atlas.
            walking=(!mapOpen || walking) && (heldHint=="Shift" || Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift));
        }
        else if(!mapOpen && !editingHud && !settingsOpen && (click=="Shift" || Input.GetKeyDown(KeyCode.LeftShift) || Input.GetKeyDown(KeyCode.RightShift)))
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
            if(!holdingReturn && pendingTravel<0 && !editingHud && !settingsOpen && (heldHint=="R" || Input.GetKeyDown(KeyCode.R)))
            {
                holdingReturn=true;
                recoveryStarted=Time.time;
            }
            if(heldHint!="R" && !Input.GetKey(KeyCode.R)) holdingReturn=false;
            hold=holdingReturn ? Time.time-recoveryStarted : 0;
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
        if(!isActiveAndEnabled || !racing || finished || RespawnInProgress) return;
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
        if(RespawnInProgress) return;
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

    void DrawKeycap(Rect cap)
    {
        if(Event.current.type!=EventType.Repaint) return;
        radar.SetVector("_Viewport",new Vector4(cap.width,cap.height,3,0));
        Graphics.DrawTexture(cap,Texture2D.whiteTexture,radar);
    }
    static Rect FlagHit(Vector2 at) => new Rect(at.x-12,at.y-23,32,35);
    static Vector2 FlagCenter(Vector2 at) => at+new Vector2(7,-8);

    // One north-up capture for both maps. Dynamic markers are drawn in map space.
    public void CaptureMap()
    {
        float extent=Mathf.Max(1,mapSpan.x,mapSpan.y)*2;
        if(!mapSurface)
            mapSurface=new RenderTexture(1024,1024,16,RenderTextureFormat.ARGB32)
                {name="Race map",useMipMap=true,autoGenerateMips=true,wrapMode=TextureWrapMode.Clamp};
        var cam=new GameObject("Map capture").AddComponent<Camera>();
        cam.enabled=false;
        cam.orthographic=true;
        cam.orthographicSize=extent*.5f;
        cam.aspect=1;
        cam.transform.SetPositionAndRotation(new Vector3(mapCenter.x,extent,mapCenter.y),Quaternion.Euler(90,0,0));
        cam.farClipPlane=extent*2;
        cam.cullingMask=mapLayers;
        cam.clearFlags=CameraClearFlags.SolidColor;
        cam.backgroundColor=new Color(.75f,.84f,.65f);
        cam.useOcclusionCulling=false;
        cam.targetTexture=mapSurface;
        var hidden=new List<Renderer>();
        void Hide(Component root)
        {
            if(!root) return;
            foreach(var item in root.GetComponentsInChildren<Renderer>())
                if(!item.forceRenderingOff) { hidden.Add(item); item.forceRenderingOff=true; }
        }
        try
        {
            Hide(horse);
            Hide(riderPreview);
            if(posts!=null) foreach(var post in posts) if(post!=null && post.cloth) Hide(post.cloth.parent);
            cam.Render();
            radar.SetTexture("_Ground",mapSurface);
            radar.SetVector("_MapHalfSize",new Vector4(mapSpan.x*.5f,mapSpan.y*.5f,0,0));
            radar.SetVector("_GroundBounds",new Vector4(mapCenter.x,mapCenter.y,1/extent,1/extent));
        }
        finally
        {
            foreach(var item in hidden) if(item) item.forceRenderingOff=false;
            cam.targetTexture=null;
            Destroy(cam.gameObject);
        }
    }

    void DrawRadar(Rect rect,Vector2 focus,float zoom,float angle,bool fullMap)
    {
        if(Event.current.type!=EventType.Repaint) return;
        float a=angle*Mathf.Deg2Rad;
        float cos=Mathf.Cos(a), sin=Mathf.Sin(a);
        radar.SetVector("_View",new Vector4(focus.x,focus.y,cos/zoom,sin/zoom));
        radar.SetVector("_Viewport",new Vector4(rect.width,rect.height,fullMap?1:0,0));
        radar.SetFloat("_MapZoom",zoom);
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
        Graphics.DrawTexture(rect,Texture2D.whiteTexture,radar);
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

    void HudLabel(Rect rect,string text,GUIStyle style,bool atlas=false)
    {
        if(Event.current.type!=EventType.Repaint) return;
        var matrix=GUI.matrix;
        float scale=matrix.m00;
        int size=style.fontSize;
        GUI.matrix=Matrix4x4.identity;
        style.fontSize=Mathf.Max(1,Mathf.RoundToInt(size*scale));
        var bounds=Pixels(rect,scale);
        if(atlas) AtlasText(bounds,text,style);
        else style.Draw(bounds,text,false,false,false,false);
        style.fontSize=size;
        GUI.matrix=matrix;
    }

    // IMGUI centres the line box. Align the visible glyphs to the same row instead.
    static Rect AlignRowText(Rect rect,float centerY,string text,GUIStyle style)
    {
        if(Event.current.type!=EventType.Repaint) return rect;
        int size=style.fontSize;
        float offset=0;
        var font=style.font;
        if(font && font.dynamic && font.fontSize>0)
        {
            int top=int.MinValue,bottom=int.MaxValue;
            foreach(char ch in text)
            {
                if(ch==' ' || !font.GetCharacterInfo(ch,out var glyph,size,style.fontStyle)) continue;
                top=Mathf.Max(top,glyph.maxY);
                bottom=Mathf.Min(bottom,glyph.minY);
            }
            if(top>bottom)
                offset=(font.ascent-.5f*font.lineHeight)*size/font.fontSize-(top+bottom)*.5f;
        }
        rect.y=Mathf.Round(centerY-offset-rect.height*.5f);
        return rect;
    }

    static float KeyFaceCenter(Rect cap) => cap.center.y-cap.height*(1.25f/26f);

    Rect hoverTarget;
    Vector2 guiOrigin;
    readonly GUIContent hoverText=new GUIContent();

    void CheckHover(Rect bounds)
    {
        if(Event.current.type!=EventType.Repaint || !GUI.enabled || !bounds.Contains(Event.current.mousePosition)) return;
        // Resolve local layout groups and scroll views before drawing the overlay.
        Vector2 min=GUIUtility.GUIToScreenPoint(bounds.min)-guiOrigin;
        Vector2 max=GUIUtility.GUIToScreenPoint(bounds.max)-guiOrigin;
        hoverTarget=new Rect(min,max-min);
    }

    void CheckButtonGrid(int selected,int columns,int rows=1)
    {
        if(Event.current.type!=EventType.Repaint) return;
        Rect r=GUILayoutUtility.GetLastRect();
        Vector2 mouse=Event.current.mousePosition;
        if(!r.Contains(mouse)) return;
        r.width/=columns;
        r.height/=rows;
        int x=Mathf.FloorToInt((mouse.x-r.x)/r.width);
        int y=Mathf.FloorToInt((mouse.y-r.y)/r.height);
        if(y*columns+x==selected) return;
        r.x+=x*r.width;
        r.y+=y*r.height;
        CheckHover(r);
    }

    void AtlasText(Rect bounds,string text,GUIStyle style)
    {
        if(Event.current.type!=EventType.Repaint) return;
        var original=style.normal.textColor;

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
                GUI.DrawTexture(Local(-9*PlayerMarkerScale,-14*PlayerMarkerScale,18*PlayerMarkerScale,28*PlayerMarkerScale),playerMarker);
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
                if(Event.current.type==EventType.Repaint)
                    style.Draw(AlignRowText(box,at.y,"S",style),"S",false,false,false,false);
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

            AtlasText(AlignRowText(caption,slot.center.y,label,style),label,style);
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

    // Normalized free space keeps edge anchors intact across aspect ratios.
    sealed class HudPart
    {
        public readonly string name;
        public float size=1;
        public Vector2 anchor=new Vector2(-1,-1);
        public Rect bounds;
        public HudPart(string label) { name=label; }
        public Rect Place(float x,float y,float w,float h,Vector2 screen)
        {
            Vector2 extent=new Vector2(w,h)*size;
            Vector2 room=Vector2.Max(Vector2.zero,screen-extent);
            Vector2 origin=anchor.x<0 ? new Vector2(Mathf.Clamp(x,0,room.x),Mathf.Clamp(y,0,room.y)) : Vector2.Scale(room,anchor);
            bounds=new Rect(origin,extent);
            return new Rect(origin/size,new Vector2(w,h));
        }
    }

    readonly HudPart[] blocks={new HudPart("按键"),new HudPart("马匹"),new HudPart("技能"),
        new HudPart("血量"),new HudPart("方向"),new HudPart("地图")};
    bool editingHud, mouseSettingsDirty, settingsVisible;
    bool settingsOpen
    {
        get=>settingsVisible;
        set
        {
            settingsVisible=value;
            if(value || !mouseSettingsDirty) return;
            PlayerPrefs.Save();
            mouseSettingsDirty=false;
        }
    }
    string clickedHint, heldHint;
    int dragged=-1;
    Vector2 grab;
    const string LayoutKey="HorseOval.Hud.v1.";
    void LayoutSettings(bool save)
    {
        if(save)
        {
            PlayerPrefs.SetInt(LayoutKey+"corner",(int)mapCorner);
            PlayerPrefs.SetFloat(LayoutKey+"diameter",mapDiameter);
        }
        else
        {
            mapCorner=(Corner)Mathf.Clamp(PlayerPrefs.GetInt(LayoutKey+"corner",(int)mapCorner),0,3);
            mapDiameter=Mathf.Clamp(PlayerPrefs.GetFloat(LayoutKey+"diameter",mapDiameter),160,320);
        }
        for(int i=0;i<blocks.Length;i++)
        {
            var b=blocks[i];
            string key=LayoutKey+i;
            if(save)
            {
                PlayerPrefs.SetFloat(key+"x",b.anchor.x);
                PlayerPrefs.SetFloat(key+"y",b.anchor.y);
                PlayerPrefs.SetFloat(key+"s",b.size);
            }
            else
            {
                b.anchor=new Vector2(PlayerPrefs.GetFloat(key+"x",-1),PlayerPrefs.GetFloat(key+"y",-1));
                b.size=Mathf.Clamp(PlayerPrefs.GetFloat(key+"s",1),.65f,1.6f);
            }
        }
        if(save) PlayerPrefs.Save();
    }

    void EditLayout(Vector2 screen,GUIStyle style)
    {
        var e=Event.current;
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        style.normal.textColor=Color.white;
        int hovered=-1;
        for(int i=0;i<blocks.Length;i++)
        {
            var b=blocks[i];
            bool over=b.bounds.Contains(e.mousePosition);
            if(over) hovered=i;
            Fill(b.bounds,new Color(.13f,.26f,.33f,.25f));
            if(over || i==2) HudLabel(b.bounds,b.name+" "+Mathf.RoundToInt(b.size*100)+"%",style);
        }
        var done=new Rect(screen.x/2-185,screen.y/2-26,370,52);
        Fill(done,new Color(.12f,.21f,.24f,.93f));
        HudLabel(done,"拖动位置 · 滚轮缩放 · 点击此处保存",style);
        CheckHover(done);
        if(GUI.Button(done,GUIContent.none,GUIStyle.none))
        {
            LayoutSettings(true);
            editingHud=false;
            dragged=-1;
            return;
        }
        if(e.type==EventType.MouseDown && e.button==0 && hovered>=0)
        {
            dragged=hovered;
            grab=e.mousePosition-blocks[dragged].bounds.position;
            e.Use();
        }
        if(e.rawType==EventType.MouseUp) dragged=-1;
        bool zoom=e.type==EventType.ScrollWheel && hovered>=0;
        if(zoom || (dragged>=0 && e.type==EventType.MouseDrag))
        {
            var b=blocks[zoom?hovered:dragged];
            var extent=b.bounds.size/b.size;
            if(zoom) b.size=Mathf.Clamp(b.size-Mathf.Sign(e.delta.y)*.05f,.65f,1.6f);
            extent*=b.size;
            Vector2 p=zoom?b.bounds.center-extent*.5f:e.mousePosition-grab;
            b.anchor=new Vector2(Mathf.Clamp01(p.x/Mathf.Max(1,screen.x-extent.x)),
                Mathf.Clamp01(p.y/Mathf.Max(1,screen.y-extent.y)));
            e.Use();
        }
    }

    void DrawHeading(Rect area,GUIStyle style)
    {
        if(Event.current.type!=EventType.Repaint) return;
        float yaw=horse.transform.eulerAngles.y;
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        float cx=area.center.x, y=area.y+38;
        var shadow=new Color(.08f,.16f,.19f,.68f);
        Fill(new Rect(cx-144,y,288,2),shadow);
        Fill(new Rect(cx-144,y,288,1),Color.white);
        for(int step=Mathf.CeilToInt((yaw-67)/5);step<=Mathf.FloorToInt((yaw+67)/5);step++)
        {
            float delta=step*5-yaw;
            float x=cx+delta*2.15f;
            bool major=step%9==0;
            float length=major?6:step%3==0?4:2;
            float alpha=Mathf.Clamp01((67-Mathf.Abs(delta))/12);
            var light=new Color(1,1,.96f,alpha);
            var shade=shadow;
            shade.a*=alpha;
            float tick=major?2:1;
            Fill(new Rect(x-tick*.5f,y+2,tick+1,length),shade);
            Fill(new Rect(x-tick*.5f,y+1,tick,length),light);
            if(!major) continue;
            string label=Directions[(step/9+8)%8];
            style.fontSize=step%18==0?17:14;
            style.normal.textColor=light;
            HudLabel(new Rect(x-22,y-40,44,24),label,style);
        }
        radar.SetVector("_Viewport",new Vector4(20,16,6,0));
        Graphics.DrawTexture(new Rect(cx-10,y-15,20,16),Texture2D.whiteTexture,radar);
    }

    void DrawAtlasTools(Rect column,GUIStyle style,Color ink)
    {
        var compass=new Vector2(column.center.x,column.y+80);
        if(Event.current.type==EventType.Repaint)
        {
            radar.SetVector("_Viewport",new Vector4(112,112,4,0));
            Graphics.DrawTexture(new Rect(compass.x-56,compass.y-56,112,112),Texture2D.whiteTexture,radar);
        }
        style.fontSize=16;
        style.alignment=TextAnchor.MiddleCenter;
        for(int i=0;i<4;i++)
        {
            float a=90*i*Mathf.Deg2Rad;
            var pt=compass+new Vector2(Mathf.Sin(a),-Mathf.Cos(a))*65;
            HudLabel(new Rect(pt.x-16,pt.y-16,32,32),Directions[2*i],style,true);
        }
        var matrix=GUI.matrix;
        float scale=matrix.m00;
        GUI.matrix=Matrix4x4.identity;
        int Px(float units)=>Mathf.Max(1,Mathf.RoundToInt(units*scale));
        style.fontSize=Px(15);
        GUILayout.BeginArea(Pixels(new Rect(column.x,column.y+190,column.width,column.height-190),scale));
        GUILayout.FlexibleSpace();
        GUILayout.BeginVertical();
        void ActionRow(string key,string caption,System.Action onClick=null)
        {
            var row=GUILayoutUtility.GetRect(0,Px(39),GUILayout.ExpandWidth(true),GUILayout.Height(Px(39)));
            var cap=new Rect(row.x,row.y+Px(6),Px(74),Px(27));
            DrawKeycap(cap);
            float centerY=KeyFaceCenter(cap);
            style.alignment=TextAnchor.MiddleCenter;
            AtlasText(AlignRowText(cap,centerY,key,style),key,style);
            style.alignment=TextAnchor.MiddleLeft;
            var label=new Rect(row.x+Px(82),cap.y,row.width-Px(82),cap.height);
            AtlasText(AlignRowText(label,centerY,caption,style),caption,style);
            if(onClick==null) return;
            hoverText.text=caption;
            row.width=Mathf.Min(row.width,label.x-row.x+Mathf.Ceil(style.CalcSize(hoverText).x)+Px(3));
            CheckHover(row);
            if(GUI.Button(row,GUIContent.none,GUIStyle.none)) onClick();
        }
        void CloseMap()
        {
            pendingTravel=-1;
            mapOpen=false;
        }
        Fill(GUILayoutUtility.GetRect(0,Px(1),GUILayout.ExpandWidth(true)),ink);
        GUILayout.Space(Px(6));
        ActionRow("长按左键","传送");
        ActionRow("M / Esc","收起",CloseMap);
        GUILayout.EndVertical();
        GUILayout.EndArea();
        GUI.matrix=matrix;
        style.fontSize=16;
        style.alignment=TextAnchor.MiddleCenter;
    }

    void DrawMap(float width,float height,Vector3 pos,GUIStyle style,bool fullMap,Rect mini=default)
    {
        float yaw=horse.transform.eulerAngles.y;
        bool overview=fullMap || mapMode==MapMode.Overview;
        bool rotate=!fullMap && mapMode==MapMode.HeadingUp;
        var mapInk=new Color(.13f,.21f,.22f);
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=16;
        var matrix=GUI.matrix;
        var frame=new Rect(36,24,width-72,height-48);
        const float sideWidth=190;
        var viewport=fullMap?new Rect(frame.x+sideWidth,frame.y+12,frame.width-2*sideWidth,frame.height-24):mini;
        var legend=new Rect(frame.x+20,frame.center.y,sideWidth-40,frame.height*.5f-22);
        float barY=legend.yMax-70-34*Mathf.Max(4,mapLegend.Length);
        if(fullMap && Event.current.type==EventType.Repaint)
        {
            radar.SetVector("_Viewport",new Vector4(frame.width,frame.height,5,0));
            Graphics.DrawTexture(frame,Texture2D.whiteTexture,radar);
            Fill(new Rect(viewport.x-2,viewport.y-2,viewport.width+4,viewport.height+4),new Color(.70f,.76f,.69f));
        }
        var center=viewport.size*.5f;
        float fit=Mathf.Min(viewport.width/Mathf.Max(1,mapSpan.x),viewport.height/Mathf.Max(1,mapSpan.y));
        float zoom=fullMap?fit*.92f:fit*.824f*(overview?1:Mathf.Pow(8,mapZoom));
        Vector2 rider=new Vector2(pos.x,pos.z);
        Vector2 focus=mapCenter;
        if(!overview) focus=rider+Vector2.ClampMagnitude(focus-rider,viewport.width*.412f/zoom*Mathf.Clamp01(1-mapZoom*2));
        Vector2 Map(float east,float north)=>center+new Vector2(east-focus.x,focus.y-north)*zoom;
        Vector2 startBadge=Map(0,0)+new Vector2(78,-20);
        Vector2 finishBadge=Map(0,finish);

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
        if(rotate)
        {
            var rotation=Quaternion.Euler(0,0,-yaw);
            offset=rotation*offset;
            finishBadge=center+(Vector2)(rotation*(finishBadge-center));
        }
        Vector2 player=viewport.center+offset;
        if(fullMap)
        {
            player.x=Mathf.Clamp(player.x,viewport.xMin+21,viewport.xMax-21);
            player.y=Mathf.Clamp(player.y,viewport.yMin+21,viewport.yMax-21);
        }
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
            style.fontSize=21;
            style.alignment=TextAnchor.UpperLeft;
            style.wordWrap=true;
            style.clipping=TextClipping.Clip;
            HudLabel(new Rect(legend.x,frame.y+24,legend.width,legend.y-frame.y-36),courseName,style,true);
            style.wordWrap=false;
            style.clipping=TextClipping.Overflow;
            float metres=Mathf.Pow(10,Mathf.Floor(Mathf.Log10(130/zoom)));
            if(metres*zoom<26) metres*=5;
            else if(metres*zoom<65) metres*=2;
            if(barY>legend.y)
            {
                style.fontSize=15;
                HudLabel(new Rect(legend.x,barY-28,150,24),$"{metres:0.##} m",style,true);
                Fill(new Rect(legend.x,barY,metres*zoom,2),mapInk);
                Fill(new Rect(legend.x,barY-5,2,7),mapInk);
                Fill(new Rect(legend.x+metres*zoom-2,barY-5,2,7),mapInk);
            }
            style.alignment=TextAnchor.MiddleCenter;
        }
        else if((finishBadge-center).magnitude<=center.x-16)
        {
            GUI.matrix=Matrix4x4.identity;
            DrawSymbol((finishBadge+viewport.position)*matrix.m00,MapSymbol.Finish,style,matrix.m00);
        }
        GUI.matrix=matrix*Matrix4x4.Translate(player)*Matrix4x4.Rotate(Quaternion.Euler(0,0,angle));
        GUI.DrawTexture(new Rect(new Vector2(-11,-21)*PlayerMarkerScale,new Vector2(22,34)*PlayerMarkerScale),playerMarker);
        GUI.matrix=matrix;
        if(fullMap)
        {
            style.alignment=TextAnchor.MiddleLeft;
            style.fontSize=17;
            DrawAtlasTools(new Rect(frame.xMax-170,frame.y+16,150,frame.height-38),style,mapInk);
            style.alignment=TextAnchor.MiddleLeft;
            DrawLegend(legend,style,mapInk);
            style.alignment=TextAnchor.MiddleCenter;
        }
        if(fullMap && racing)
        {
            for(int i=0;i<posts.Length;i++)
            {
                if(!posts[i].unlocked) continue;
                var at=Map(checkpoints[i].x,checkpoints[i].y)+viewport.position;
                var target=FlagHit(at);
                var e=Event.current;
                bool inside=GUI.enabled && viewport.Contains(e.mousePosition) && target.Contains(e.mousePosition);
                if(inside && !holdingReturn && !RespawnInProgress && HP>0) CheckHover(target);
                if(inside && e.type==EventType.MouseDown && e.button==0 && !holdingReturn && !RespawnInProgress && HP>0)
                {
                    pendingTravel=i;
                    recoveryStarted=Time.time;
                    e.Use();
                }
                if(pendingTravel!=i || e.type==EventType.Layout) continue;
                if(!inside || (e.rawType==EventType.MouseUp && e.button==0))
                    pendingTravel=-1;
                else if(e.type==EventType.Repaint)
                {
                    float elapsedHold=Time.time-recoveryStarted;
                    // Match the 20-unit target radius.
                    DrawHoldRing(FlagCenter(at),26f*20f/22f,elapsedHold);
                    if(elapsedHold>=ReturnHold) Travel(i);
                }
            }
        }
    }

    void OnGUI()
    {
        if(!horse || posts==null) return;
        bool primaryDown=Event.current.type==EventType.MouseDown && Event.current.button==0;
        if(!debugMoved && !debugOpen)
        {
            float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
            debugRect.x=Screen.width-24*scale-ButtonWidth;
            debugRect.y=mapCorner==Corner.TopRight ? (mapDiameter*blocks[5].size+56)*scale : 80*scale;
        }
        debugRect.size=new Vector2(PanelWidth,PanelHeight);
        debugRect.x=Mathf.Clamp(debugRect.x,0,Mathf.Max(0,Screen.width-(debugOpen?debugRect.width:ButtonWidth)));
        debugRect.y=Mathf.Clamp(debugRect.y,0,Mathf.Max(0,Screen.height-(debugOpen?debugRect.height:ButtonHeight)));
        // Keep clicks over the floating panel out of the map's travel buttons.
        Rect hit=debugOpen?debugRect:DebugButton;
        bool enabled=GUI.enabled;
        if(!settingsOpen && !editingHud && (!mapOpen || debugOpen) && hit.Contains(Event.current.mousePosition)) GUI.enabled=false;
        hoverTarget=default;
        if(Event.current.type==EventType.Repaint) guiOrigin=GUIUtility.GUIToScreenPoint(Vector2.zero);
        DrawHud();
        GUI.enabled=enabled;
        if(black>0 && Event.current.type==EventType.Repaint)
        {
            GUI.depth=-1000;
            Fill(new Rect(0,0,Screen.width,Screen.height),new Color(0,0,0,black));
            GUI.depth=0;
        }
        if(!settingsOpen && !editingHud && (!mapOpen || debugOpen)) DrawDebug();
        if(hoverTarget.width>0 && Event.current.type==EventType.Repaint && black<=0 && pendingTravel<0 && !holdingReturn)
        {
            float scale=Mathf.Clamp(Mathf.Min(Screen.width/1280f,Screen.height/720f),.8f,2f);
            var rect=hoverTarget;
            rect.min-=Vector2.one*(20*scale);
            rect.max+=Vector2.one*(20*scale);
            radar.SetVector("_Viewport",new Vector4(rect.width/scale,rect.height/scale,7,Time.unscaledTime));
            Graphics.DrawTexture(rect,Texture2D.whiteTexture,radar);
        }
        if(primaryDown && Event.current.type==EventType.Used &&
            (GUIUtility.hotControl!=0 || pendingTravel>=0 || heldHint!=null || dragged>=0))
        {
            cursorHeld=true;
            cursorDownAt=Time.unscaledTime;
        }
        DrawCursor();
    }

    Rect DebugButton => new Rect(debugRect.x,debugRect.y,ButtonWidth,ButtonHeight);

    void DrawDebug()
    {
        int depth=GUI.depth;
        GUI.depth=-2000;

        int size=Mathf.Clamp(Mathf.RoundToInt(Screen.height/40f),28,42);
        if(debugLabel==null || debugLabel.fontSize!=size)
        {
            debugLabel=new GUIStyle(GUI.skin.label){font=hudFont,fontSize=size,fontStyle=FontStyle.Normal};
            debugLabel.normal.textColor=Color.white;
            debugButton=new GUIStyle(GUI.skin.button){font=hudFont,fontSize=size,fontStyle=FontStyle.Normal};
            debugButton.normal.textColor=Color.white;
            debugButton.hover=debugButton.normal;
            debugButton.onHover=debugButton.onNormal;
            debugLabel.hover=debugLabel.normal;
        }
        if(debugOpen)
        {
            Vector2 before=debugRect.position;
            debugRect=GUILayout.Window(GetInstanceID(),debugRect,DebugWindow,"",
                GUIStyle.none,GUILayout.Width(PanelWidth),GUILayout.Height(PanelHeight));
            if(debugRect.position!=before) debugMoved=true;
        }
        else
        {
            CheckHover(DebugButton);
            DrawKeycap(DebugButton);
            var alignment=debugLabel.alignment;
            debugLabel.alignment=TextAnchor.MiddleCenter;
            debugLabel.normal.textColor=new Color(.09f,.14f,.17f);
            if(Event.current.type==EventType.Repaint)
                debugLabel.Draw(new Rect(debugRect.x,debugRect.y,ButtonWidth,ButtonHeight-6),"调试面板  +",false,false,false,false);
            debugLabel.normal.textColor=Color.white;
            debugLabel.alignment=alignment;
            if(GUI.Button(DebugButton,GUIContent.none,GUIStyle.none)) debugOpen=true;
        }
        GUI.depth=depth;
    }

    bool DebugAction(string title,float height)
    {
        bool clicked=GUILayout.Button(title,debugButton,GUILayout.Height(height));
        if(Event.current.type==EventType.Repaint) CheckHover(GUILayoutUtility.GetLastRect());
        return clicked;
    }

    void DebugWindow(int id)
    {
        Fill(new Rect(0,0,PanelWidth,PanelHeight),new Color(.055f,.075f,.10f,.99f));
        Fill(new Rect(0,0,PanelWidth,84),new Color(.12f,.17f,.21f));
        GUI.Label(new Rect(20,6,PanelWidth-110,72),"调试面板   /   拖动标题栏",debugLabel);
        CheckHover(new Rect(PanelWidth-80,8,68,68));
        if(GUI.Button(new Rect(PanelWidth-80,8,68,68),"-",debugButton)) debugOpen=false;
        GUILayout.Space(92);
        debugScroll=GUILayout.BeginScrollView(debugScroll,false,true,GUILayout.Height(PanelHeight-108));
        GUILayout.BeginVertical(GUI.skin.box);
        if(riderPreview && riderPreview.Seat && brain && brain.OutputCamera)
        {
            float offset=brain.OutputCamera.WorldToViewportPoint(riderPreview.Seat.position).x-.5f;
            GUILayout.Label($"骑手座位距屏幕中心  {offset*100:+0.0;-0.0;0.0}%（右为正）",debugLabel);
        }
        if(DebugAction("调整 HUD 位置和大小",68))
        {
            debugOpen=false;
            mapOpen=false;
            pendingTravel=-1;
            editingHud=true;
        }
        if(DebugAction("恢复 HUD 默认布局",64))
        {
            foreach(var b in blocks) { b.anchor=new Vector2(-1,-1); b.size=1; }
            mapCorner=Corner.TopRight;
            mapDiameter=210;
            LayoutSettings(true);
        }
        GUILayout.Label("Shift 步态控制",debugLabel);
        bool holdMode=GUILayout.Toolbar(holdToWalk?1:0,ShiftOptions,debugButton,GUILayout.Height(72))==1;
        CheckButtonGrid(holdMode?1:0,ShiftOptions.Length);
        if(holdMode!=holdToWalk)
        {
            holdToWalk=holdMode;
            walking=false;
        }
        if(DebugAction(showFlagCount?"旗子计数  ·  显示":"旗子计数  ·  隐藏",68))
            showFlagCount=!showFlagCount;
        GUILayout.EndVertical();
        GUILayout.BeginVertical(GUI.skin.box);
        GUILayout.Label("小地图位置",debugLabel);
        var corner=(Corner)GUILayout.SelectionGrid((int)mapCorner,Corners,2,debugButton,GUILayout.Height(144));
        CheckButtonGrid((int)corner,2,2);
        if(corner!=mapCorner) { mapCorner=corner; blocks[5].anchor=new Vector2(-1,-1); }
        GUILayout.Label($"小地图直径    {mapDiameter:0}",debugLabel);
        mapDiameter=GUILayout.HorizontalSlider(mapDiameter,160,320);
        GUILayout.Space(6);
        MinimapMode=(MapMode)GUILayout.Toolbar((int)mapMode,Modes,debugButton,GUILayout.Height(72));
        CheckButtonGrid((int)mapMode,Modes.Length);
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
            riderPreview.DrawRiderOptions(debugButton,CheckHover);
            GUILayout.EndVertical();
        }
        GUILayout.EndScrollView();
        GUI.DragWindow(new Rect(0,0,PanelWidth-84,84));
    }

    [System.Serializable]
    class KeyHint
    {
        public string key, label;
    }

    [SerializeField, InspectorName("左上角按键提示")] KeyHint[] keyHints =
    {
        new KeyHint { key="R", label="重生" },
        new KeyHint { key="M", label="地图" },
        new KeyHint { key="Shift", label="切换步态" },
        new KeyHint { key="Tab", label="切换UI布局" },
        new KeyHint { key="Esc", label="设置" }
    };

    void DrawHoldRing(Vector2 center,float radius,float duration)
    {
        // Zero progress selects the minimap path in the shared radar shader.
        if(duration<=0f) return;
        var ring=new Rect(center.x-radius,center.y-radius,2*radius,2*radius);
        radar.SetVector("_Viewport",new Vector4(52,52,0,Mathf.Clamp01(duration/ReturnHold)));
        Graphics.DrawTexture(ring,Texture2D.whiteTexture,radar);
    }

    void DrawSettings(Vector2 screen,GUIStyle style)
    {
        var panel=new Rect(screen.x*.5f-160,screen.y*.5f-186,320,372);
        Fill(new Rect(0,0,screen.x,screen.y),new Color(0,0,0,.5f));
        Fill(panel,new Color(.96f,.95f,.86f));
        style.alignment=TextAnchor.MiddleCenter;
        style.fontSize=20;
        HudLabel(new Rect(panel.x,panel.y+8,320,40),"设置",style,true);
        style.fontSize=16;
        bool Option(int index,string label,float offset=0,float width=272)
        {
            var rect=new Rect(panel.x+24+offset,panel.y+54+index*52,width,44);
            DrawKeycap(rect);
            CheckHover(rect);
            HudLabel(new Rect(rect.x,rect.y-3,rect.width,rect.height),label,style,true);
            return GUI.Button(rect,GUIContent.none,GUIStyle.none);
        }
        if(Option(0,holdToWalk?"Shift  ·  长按步行":"Shift  ·  切换步态"))
        {
            holdToWalk=!holdToWalk;
            walking=false;
        }
        if(Option(1,showFlagCount?"旗子计数  ·  显示":"旗子计数  ·  隐藏")) showFlagCount=!showFlagCount;
        int Adjust(int index,string label)
        {
            HudLabel(new Rect(panel.x+68,panel.y+54+index*52,184,44),label,style,true);
            bool less=Option(index,"-",0,44);
            bool more=Option(index,"+",228,44);
            return less?-1:more?1:0;
        }
        int pixels=Mathf.Clamp(cursorPixels+4*Adjust(2,$"鼠标大小  {cursorPixels} px"),20,256);
        float sensitivity=Mathf.Clamp(lookSensitivity+.1f*Adjust(3,$"镜头灵敏度  {lookSensitivity:F1}×"),.1f,3f);
        bool reset=Option(4,"恢复鼠标默认设置");
        mouseSettingsDirty|=reset || pixels!=cursorPixels || sensitivity!=lookSensitivity;
        if(reset)
        {
            PlayerPrefs.DeleteKey(CursorKey);
            PlayerPrefs.DeleteKey(LookKey);
            pixels=Mathf.Clamp(SystemCursorPixels(),20,256);
            sensitivity=1;
        }
        if(pixels!=cursorPixels)
        {
            cursorPixels=pixels;
            if(!reset) PlayerPrefs.SetInt(CursorKey,pixels);
        }
        if(sensitivity!=lookSensitivity)
        {
            lookSensitivity=sensitivity;
            ApplyLook(sensitivity);
            if(!reset) PlayerPrefs.SetFloat(LookKey,sensitivity);
        }
        if(Option(5,"Esc  ·  返回")) settingsOpen=false;
    }

    void DrawKeyHints(float scale,Rect bounds,GUIStyle style)
    {
        if(keyHints.Length==0) return;
        // Rasterize text at the display resolution instead of shrinking a 16px glyph.
        var matrix=GUI.matrix;
        GUI.matrix=Matrix4x4.identity;
        float size=scale;
        int Px(float value)=>Mathf.RoundToInt(value*size);
        int rowHeight=Px(46), width=Px(206), pad=Px(5);
        int height=rowHeight*keyHints.Length+2*pad;
        var panel=new Rect(Mathf.Round(bounds.x*scale),Mathf.Round(bounds.y*scale),width+Px(12),height);
        GUILayout.BeginArea(panel);
        GUILayout.BeginVertical();
        GUILayout.Space(pad);
        style.fontSize=Px(18);
        foreach(var hint in keyHints)
        {
            var row=GUILayoutUtility.GetRect(panel.width,rowHeight,GUILayout.Height(rowHeight));
            string action=hint.key=="Shift" && holdToWalk?"长按步行":hint.key=="Tab"?"调整布局":hint.label;
            hoverText.text=action;
            var button=new Rect(row.x+Px(6),row.y+Px(3),Px(84)+style.CalcSize(hoverText).x,row.height-Px(6));
            bool usable=GUI.enabled && !mapOpen && !editingHud && !settingsOpen && !RespawnInProgress &&
                (hint.key=="M" || hint.key=="Tab" || hint.key=="Esc" || hint.key=="Shift" || (hint.key=="R" && racing && HP>0));
            if(usable)
            {
                var e=Event.current;
                CheckHover(button);
                if(hint.key=="R" || (hint.key=="Shift" && holdToWalk))
                {
                    bool inside=button.Contains(e.mousePosition);
                    if(inside && e.type==EventType.MouseDown && e.button==0)
                    {
                        heldHint=hint.key;
                        e.Use();
                    }
                    if(heldHint==hint.key && e.type!=EventType.Layout && (!inside || (e.rawType==EventType.MouseUp && e.button==0)))
                        heldHint=null;
                }
                else if(GUI.Button(button,GUIContent.none,GUIStyle.none)) clickedHint=hint.key;
            }
            if(Event.current.type!=EventType.Repaint) continue;
            style.alignment=TextAnchor.MiddleCenter;
            hoverText.text=hint.key;
            float w=Mathf.Clamp(style.CalcSize(hoverText).x+Px(10),Px(28),Px(64));
            var cap=new Rect(row.x+Px(12),Mathf.Round(row.center.y-Px(13)),w,Px(26));
            if(hint.key=="R" && racing && !dead && travelTo<0 && hold>0f)
                DrawHoldRing(cap.center,Px(26),hold);
            DrawKeycap(cap);
            style.normal.textColor=new Color(.09f,.14f,.17f);
            float centerY=KeyFaceCenter(cap);
            style.Draw(AlignRowText(cap,centerY,hint.key,style),hint.key,false,false,false,false);
            style.alignment=TextAnchor.MiddleLeft;
            var text=AlignRowText(new Rect(row.x+Px(84),cap.y,width-Px(72),cap.height),centerY,action,style);
            var shadow=text;
            shadow.y+=Mathf.Max(1,Px(1.5f));
            style.normal.textColor=new Color(.06f,.11f,.13f,.65f);
            style.Draw(shadow,action,false,false,false,false);
            style.normal.textColor=Color.white;
            style.Draw(text,action,false,false,false,false);
        }
        GUILayout.EndVertical();
        GUILayout.EndArea();
        GUI.matrix=matrix;
    }
    void DrawGaitStatus(float scale,Rect bounds,GUIStyle style)
    {
        var matrix=GUI.matrix;
        GUI.matrix=Matrix4x4.identity;
        float size=scale;
        int Px(float units)=>Mathf.RoundToInt(units*size);

        int width=Px(96);
        int iconHeight=Px(68), gap=Px(6), countHeight=Px(28);
        int height=iconHeight+(showFlagCount?gap+countHeight:0);
        var area=new Rect(Mathf.Round(bounds.x*scale),Mathf.Round(bounds.y*scale),width,height);
        GUILayout.BeginArea(area);
        GUILayout.BeginVertical();
        if(showFlagCount)
        {

            var row=GUILayoutUtility.GetRect(width,countHeight,GUILayout.Height(countHeight));
            if(Event.current.type==EventType.Repaint)
            {
                DrawSymbol(new Vector2(row.x+Px(14),row.center.y),MapSymbol.Checkpoint,style,size);
                string count=$"× {level-1}";
                style.fontSize=Px(20);
                style.alignment=TextAnchor.MiddleLeft;
                var label=new Rect(row.x+Px(35),row.y,Px(61),row.height);
                style.normal.textColor=Color.white;
                style.Draw(label,count,false,false,false,false);
            }
            GUILayout.Space(gap);
        }
        var pose=GUILayoutUtility.GetRect(width,iconHeight,GUILayout.Height(iconHeight));
        var icon=walking?walkIcon:runIcon;
        if(icon)
        {
            if(walking)
            {
                // Match torso size, then pin the dock in both 384 x 270 silhouettes.
                const float torsoScale=.90f;
                float pixel=Mathf.Min(pose.width/384f,pose.height/270f);
                var walkDock=new Vector2(262,94);
                var runDock=new Vector2(243,92);
                var imageCenter=new Vector2(192,135);
                var dock=pose.center+(runDock-imageCenter)*pixel;
                pose.size*=torsoScale;
                pose.center=dock-(walkDock-imageCenter)*(pixel*torsoScale);
            }
            GUI.DrawTexture(pose,icon,ScaleMode.ScaleToFit,true,0f,new Color(1f,1f,1f,.60f),0f,0f);
        }
        GUILayout.EndVertical();
        GUILayout.EndArea();
        GUI.matrix=matrix;
    }
    void DrawSkillIcons(Rect area)
    {
        float right=area.xMax,bottom=area.yMax;
        if(activeSkillIcon)
        {
            GUI.DrawTexture(new Rect(right-72,bottom-72,72,72),activeSkillIcon,ScaleMode.ScaleToFit);
            right-=84;
        }
        if(passiveSkillIcon)
            GUI.DrawTexture(new Rect(right-52,bottom-52,52,52),passiveSkillIcon,ScaleMode.ScaleToFit);
    }
    void DrawHud()
    {
        float scale=Mathf.Min(Screen.width/1280f,Screen.height/720f);
        GUI.matrix=Matrix4x4.Scale(new Vector3(scale,scale,1));
        float width=Screen.width/scale;
        var style=new GUIStyle(GUI.skin.label){font=hudFont,fontSize=18,fontStyle=FontStyle.Normal,padding=new RectOffset()};
        style.normal.textColor=Color.white;
        Color ink=new Color(.055f,.075f,.1f,.91f);
        Vector3 pos=horse.transform.position;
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
            Row(46,46,Color.white,$"{(int)elapsed/60:00}:{elapsed%60:00.00}");
            Row(112,17,Mint,$"LEVEL {level}       CAMPS {level-1} / {posts.Length}       HP {HP:0} / {MaxHP:0}");
            Fill(new Rect(panel.x+30,panel.y+158,panel.width-60,1),new Color(1,1,1,.25f));
            Row(171,16,Color.white,"ENTER    /    Race again");
            GUI.matrix=Matrix4x4.identity;
            return;
        }
        float height=Screen.height/scale;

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
        style.fontSize=18;
        Vector2 screen=new Vector2(width,height);
        void Module(float factor) => GUI.matrix=Matrix4x4.Scale(new Vector3(scale*factor,scale*factor,1));
        var bar=blocks[3].Place(width/2-170*blocks[3].size,height-24-26*blocks[3].size,340,26,screen);
        Module(blocks[3].size);
        if(Event.current.type==EventType.Repaint)
        {
            float health=Mathf.Clamp01(HP/Mathf.Max(1f,MaxHP));
            radar.SetVector("_Viewport",new Vector4(bar.width,bar.height,2,health));
            Graphics.DrawTexture(bar,Texture2D.whiteTexture,radar);

            float pixels=GUI.matrix.m00;
            GUI.matrix=Matrix4x4.identity;
            string hp=$"{HP:0}/{MaxHP:0}";
            style.fontSize=Mathf.Max(1,Mathf.RoundToInt(16*pixels));
            style.alignment=TextAnchor.MiddleCenter;
            var label=AlignRowText(Pixels(bar,pixels),bar.center.y*pixels,hp,style);
            var shadow=label;
            shadow.y+=Mathf.Max(1,Mathf.RoundToInt(1.25f*pixels));
            style.normal.textColor=new Color(.04f,.10f,.07f,.78f);
            style.Draw(shadow,hp,false,false,false,false);
            style.normal.textColor=Color.white;
            style.Draw(label,hp,false,false,false,false);
            style.fontSize=18;
            Module(blocks[3].size);
        }
        const float margin=28;
        float diameter=mapDiameter*blocks[5].size;
        bool left=mapCorner==Corner.TopLeft || mapCorner==Corner.BottomLeft;
        bool top=mapCorner==Corner.TopLeft || mapCorner==Corner.TopRight;
        var mini=blocks[5].Place(left?margin:width-margin-diameter,top?margin:height-margin-diameter,mapDiameter,mapDiameter,screen);
        float gap=blocks[5].anchor.x<0?diameter+24:0;
        float keyBase=Mathf.Clamp(.92f-.12f*(scale-1),.78f,1);
        float keyScale=keyBase*blocks[0].size;
        // Offset the layout padding so the visible cap aligns with the map rim.
        var keys=blocks[0].Place(margin-12*keyScale+(left && top?gap:0),margin-15*keyScale,218*keyBase,(46*keyHints.Length+10)*keyBase,screen);
        // Keycaps are rasterized at their final screen size.
        keys.position=blocks[0].bounds.position/keyScale;
        DrawKeyHints(scale*keyScale,keys,style);
        int horseHeight=showFlagCount?102:68;
        var gait=blocks[1].Place(margin-blocks[1].size+(left && !top?gap:0),height-margin-(horseHeight-7)*blocks[1].size,96,horseHeight,screen);
        DrawGaitStatus(scale*blocks[1].size,gait,style);
        Module(blocks[2].size);
        DrawSkillIcons(blocks[2].Place(width-margin-136*blocks[2].size,height-margin-72*blocks[2].size-(!left && !top?gap:0),136,72,screen));
        Module(blocks[4].size);
        DrawHeading(blocks[4].Place(width/2-154*blocks[4].size,16,308,46,screen),style);
        Module(blocks[5].size);
        DrawMap(width,height,pos,style,false,mini);
        Module(1);
        if(editingHud) EditLayout(screen,style);
        if(settingsOpen) DrawSettings(screen,style);
        if(mapOpen)
        {
            Fill(new Rect(0,0,width,height),new Color(0,0,0,.68f));
            DrawMap(width,height,pos,style,fullMap:true);
        }
        GUI.matrix=Matrix4x4.identity;
    }

    void OnApplicationFocus(bool focused)
    {
        windowFocused=focused;
        if(focused) return;
        cursorDownAt=-1;
        cursorHeld=false;
        Cursor.visible=previousCursorVisible;
        heldHint=clickedHint=null;
        pendingTravel=-1;
        holdingReturn=false;
    }

    void OnDisable()
    {
        settingsOpen=false;
        ApplyLook(1);
        Cursor.visible=previousCursorVisible;
        pendingTravel=-1;
        if(recovering) FinishRecovery();
        if(horse) horse.ForwardSpeedCap=float.PositiveInfinity;
    }

    void OnDestroy()
    {
        if(horse) horse.BeforeStateTick-=ResolveFallBeforeInput;
        RestoreCamera();
        if(posts!=null) foreach(var p in posts) if(p != null) { Destroy(p.fabric); Destroy(p.foldPose); }
        if(playerMarker) Destroy(playerMarker);
        if(finishMarker) Destroy(finishMarker);
        if(mapSurface) { mapSurface.Release(); Destroy(mapSurface); }
        if(radar) Destroy(radar);
        foreach(var mat in materials) Destroy(mat);
    }
}

