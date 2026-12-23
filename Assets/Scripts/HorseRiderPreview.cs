using System.Collections.Generic;
using UnityEngine;

// HorseOval only. The preview never adds components to the horse or its rig.
[DefaultExecutionOrder(11000)]
public sealed class HorseRiderPreview : MonoBehaviour
{
    [SerializeField] Transform horse;
    static readonly string[] Labels = { "Compact    /    4 heads", "Stylized    /    5.5 heads", "Classic    /    7 heads" };
    readonly Mesh[] helmets = new Mesh[3];
    Body body;
    Horse mount;
    HorseHeadController horseHead;
    float lookYaw;
    MeshFilter head;
    Transform torso;
    const float BeltTop = .15f, WaistWidth = .28f, WaistDepth = .18f;
    float tuck;
    float kneeSwing, shinSwing, bootSwing;
    Vector3? restingGrip;
    Vector3 bodyMotion;
    float? restingSeatHeight;
    Material[] materials;
    MeshFilter filter;
    public Transform Seat => filter ? filter.transform : null;
    Transform[] bones;
    Matrix4x4[] bind;
    readonly Transform[] hands = new Transform[2], boots = new Transform[2];
    Mesh glove, boot;
    static readonly float[] Trunk = { .54f, .73f, .86f };
    static readonly Vector3 Hip = new Vector3(0, .135f, 0);
    static Vector3 Shoulder(int style, int side) => new Vector3(.285f * side, .85f * Trunk[style], .043f);
    int selected = 2;

    void Start()
    {
        mount = horse ? horse.GetComponent<Horse>() : null;
        horseHead = horse ? horse.GetComponentInChildren<HorseHeadController>(true) : null;
        var skin = horse ? horse.GetComponentInChildren<SkinnedMeshRenderer>() : null;
        if (skin && skin.sharedMesh)
        {
            bones = skin.bones;
            bind = skin.sharedMesh.bindposes;
        }
        // Bind-space samples below are specific to Horse_SkinAdjusted.
        if (bones == null || bones.Length < 6 || bind.Length < 6 ||
            !bones[0] || bones[0].name != "Bone_Core" || !bones[1] || bones[1].name != "Bone_Body" ||
            !bones[2] || bones[2].name != "Bone_Neck" || !bones[3] || bones[3].name != "Bone_Neck1" ||
            !bones[5] || bones[5].name != "Bone_RightFront")
        {
            Debug.LogWarning("Rider preview requires the Horse_SkinAdjusted skeleton.", this);
            enabled = false;
            return;
        }

        filter = new GameObject("Rider whitebox", typeof(MeshFilter), typeof(MeshRenderer)).GetComponent<MeshFilter>();
        filter.transform.SetParent(transform, false);
        var shader = Shader.Find("Standard");
        materials = new[] {
            new Material(shader) { color = new Color(.96f,.95f,.91f) },
            new Material(shader) { color = new Color(.70f,.75f,.78f) },
            new Material(shader) { color = new Color(.44f,.50f,.55f) }
        };
        filter.GetComponent<MeshRenderer>().sharedMaterials = materials;
        body = new Body();
        filter.sharedMesh = body.mesh;
        torso = new GameObject("Chest pivot").transform;
        torso.SetParent(filter.transform, false);
        head = Attach("Head", null, materials).GetComponent<MeshFilter>();
        var builder = new Shape();
        builder.Part(0, Vector3.back * .102f, Vector3.forward * .125f, .086f, .067f,
            (0,0),(.07f,.72f),(.22f,.86f),(.46f,1),(.67f,.98f),(.87f,.80f),(.96f,.55f),(1,0));
        glove = builder.Finish("Glove", 1);

        builder = new Shape();
        builder.Part(0, new Vector3(0,.005f,-.115f), new Vector3(0,-.028f,.31f), .098f,.082f,
            (0,0),(.04f,.76f),(.12f,.97f),(.28f,1.04f),(.45f,.95f),(.64f,.82f),
            (.82f,.78f),(.91f,.70f),(.97f,.52f),(1,0));
        builder.FlattenShoeBase(-.074f);
        builder.Oval(0, new Vector3(0,.041f,.022f),.085f,.095f,.106f);
        builder.Part(1, new Vector3(0,-.1f,.094f), new Vector3(0,-.068f,.094f),.099f,.216f,
            (0,0),(0,.96f),(.6f,1),(1,.97f),(1,0));
        builder.Part(1, new Vector3(0,-.135f,-.042f), new Vector3(0,-.095f,-.042f),
            .078f,.078f,(0,0),(0,.92f),(1,1),(1,0));
        boot = builder.Finish("Riding boot", 2);
        for (int i = 0; i < 2; i++)
        {
            boots[i] = Attach("Boot", boot, materials[2], materials[1]);
            hands[i] = Attach(i == 0 ? "Left palm" : "Right palm", glove, materials[2]);
        }
        Select(selected);
    }

    Transform Attach(string label, Mesh mesh, params Material[] palette)
    {
        var part = new GameObject(label, typeof(MeshFilter), typeof(MeshRenderer));
        part.transform.SetParent(filter.transform, false);
        part.GetComponent<MeshFilter>().sharedMesh = mesh;
        part.GetComponent<MeshRenderer>().sharedMaterials = palette;
        return part.transform;
    }

    void Select(int choice)
    {
        restingGrip = null;
        bodyMotion = Vector3.zero;
        selected = choice;
        filter.gameObject.SetActive(choice >= 0);
        if (choice < 0) return;
        if (!helmets[choice]) helmets[choice] = BuildHead(choice);
        head.sharedMesh = helmets[choice];
        PoseRider();
    }

    void LateUpdate()
    {
        if (mount)
        {
            mount.EnsureSpeedReferences();
            float speed = Mathf.Max(0f, mount.horizontalSpeed);
            float target = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0f, mount.InitialRunSpeed, speed));
            tuck = Mathf.Lerp(tuck, target, 1f - Mathf.Exp(-8f * Time.deltaTime));
            if (target == 0f && tuck < .001f) tuck = 0f;
        }
        PoseRider();
    }

    void PoseRider()
    {
        if (selected < 0 || !filter || !bones[0] || !bones[1]) return;
        // Approximate the two bone weights at the centre of the horse's back in bind space.
        var a = bones[0].localToWorldMatrix * bind[0];
        var b = bones[1].localToWorldMatrix * bind[1];
        var point = new Vector3(0, 2.55f, -.14f);
        var seat = Vector3.Lerp(a.MultiplyPoint3x4(point), b.MultiplyPoint3x4(point), .78f);
        var forward = Vector3.Lerp(a.MultiplyVector(Vector3.forward), b.MultiplyVector(Vector3.forward), .78f);
        var up = Vector3.Lerp(a.MultiplyVector(Vector3.up), b.MultiplyVector(Vector3.up), .78f);
        filter.transform.SetPositionAndRotation(seat, Quaternion.LookRotation(forward, up));
        float scale = forward.magnitude;
        filter.transform.localScale = Vector3.one * scale;

        // Filter actual back motion in horse space. A change of pace produces a
        // larger swing than the small motion that remains at steady speed.
        float height = Vector3.Dot(seat - horse.position, horse.up);
        float dt = Time.deltaTime;
        float baseline = Mathf.Lerp(restingSeatHeight ?? height, height, 1f - Mathf.Exp(-4f * dt));
        restingSeatHeight = baseline;
        float pace = mount ? Mathf.Clamp01(mount.horizontalSpeed / Mathf.Max(.01f, mount.InitialRunSpeed)) : 0f;
        float change = Mathf.SmoothStep(0f, 1f, pace) - tuck;
        float bounce = Mathf.Clamp((height - baseline) / .06f, -1f, 1f);
        float drive = Mathf.Clamp(3f * change + .35f * bounce * tuck, -1f, 1f);
        kneeSwing = Mathf.Lerp(kneeSwing, drive, 1f - Mathf.Exp(-12f * dt));
        shinSwing = Mathf.Lerp(shinSwing, kneeSwing, 1f - Mathf.Exp(-7f * dt));
        bootSwing = Mathf.Lerp(bootSwing, shinSwing, 1f - Mathf.Exp(-5f * dt));

        var neck = bones[2].localToWorldMatrix * bind[2];
        var crest = bones[3].localToWorldMatrix * bind[3];
        var shoulder = bones[5].localToWorldMatrix * bind[5];
        // Follow the neck from the withers (2510/13345) via 1810/13480 to 1872/18632.
        // The mesh is non-readable in play mode. No per-frame BakeMesh is needed.
        for (int i = 0; i < 2; i++)
        {
            int side = i * 2 - 1;
            Vector3 pointOnNeck = new Vector3(side * .197475f, 2.69205f, .54552f);
            Vector3 normal = new Vector3(side * .498f, .79f, -.357f);
            Vector4 w = i == 0 ? new Vector4(.39984f,.483423f,.116737f,0)
                : new Vector4(.378182f,.46328f,.119115f,.039423f);
            // Shorter riders advance less because their shoulders travel less.
            float travel = tuck * Trunk[selected] / Trunk[2];
            float mid = Mathf.Min(1f, travel * 2f);
            float far = Mathf.Max(0f, travel * 2f - 1f);
            pointOnNeck = Vector3.Lerp(pointOnNeck, new Vector3(side * .232083f, 2.738879f, .731668f), mid);
            normal = Vector3.Lerp(normal, new Vector3(side * .857982f, .468447f, -.210771f), mid);
            w = Vector4.Lerp(w, i == 0 ? new Vector4(.142226f,.653581f,.204193f,0)
                : new Vector4(.140406f,.625166f,.211185f,.023243f), mid);
            pointOnNeck = Vector3.Lerp(pointOnNeck, new Vector3(side * .264686f, 2.735445f, .895685f), far);
            normal = Vector3.Lerp(normal, new Vector3(side * .953624f, .275797f, -.120573f), far);
            w = Vector4.Lerp(w, i == 0 ? new Vector4(.042843f,.695123f,.262034f,0)
                : new Vector4(.053365f,.669066f,.269104f,.008465f), far);
            var surface = b.MultiplyPoint3x4(pointOnNeck)*w.x + neck.MultiplyPoint3x4(pointOnNeck)*w.y
                + crest.MultiplyPoint3x4(pointOnNeck)*w.z + shoulder.MultiplyPoint3x4(pointOnNeck)*w.w;
            var outward = (b.MultiplyVector(normal)*w.x + neck.MultiplyVector(normal)*w.y
                + crest.MultiplyVector(normal)*w.z + shoulder.MultiplyVector(normal)*w.w).normalized;
            var palm = surface + outward * (.07f * scale);
            hands[i].SetPositionAndRotation(palm, Quaternion.LookRotation(Vector3.ProjectOnPlane(forward, outward), outward));
        }

        // Measure both contacts relative to the back before moving the rider.
        // Only share stride motion, not the deliberate reach when changing posture.
        var grip = (hands[0].localPosition + hands[1].localPosition) * .5f;
        var average = Vector3.Lerp(restingGrip ?? grip, grip, 1f - Mathf.Exp(-Mathf.Lerp(3f, 18f, Mathf.Clamp01(Mathf.Abs(change) * 10f)) * dt));
        restingGrip = average;
        var excursion = grip - average;
        float running = tuck * tuck;
        var follow = new Vector3(0, Mathf.Clamp(.55f * excursion.y, -.04f, .04f),
            Mathf.Clamp(.55f * excursion.z, -.045f, .045f)) * running;
        bodyMotion = Vector3.Lerp(bodyMotion, follow, 1f - Mathf.Exp(-28f * dt));

        // The saddle point already carries the horse's full vertical stride.
        var shift = new Vector3(0, .065f, -.02f) * tuck + bodyMotion;
        filter.transform.position += filter.transform.rotation * shift * scale;
        float flex = Mathf.Clamp((bodyMotion.z - bodyMotion.y) * 24f, -2f, 2f);
        // Follow the horse's chosen side, including its turn reversal and return to center.
        float look = horseHead && horseHead.isActiveAndEnabled ? horseHead.BackingLookYaw : 0f;
        float targetYaw = 105f * Mathf.Clamp(look / 40f, -1f, 1f) * (1f - tuck);
        lookYaw = Mathf.Lerp(lookYaw, targetYaw, 1f - Mathf.Exp(-14f * dt));
        if (targetYaw == 0f && Mathf.Abs(lookYaw) < .05f) lookYaw = 0f;
        // The hands stay on the neck, so the shoulder girdle turns less than the head.
        PoseTorso(55f * tuck + flex, lookYaw * .19f);
        head.transform.rotation = Quaternion.Slerp(filter.transform.rotation, horse.rotation, .75f)
            * Quaternion.Euler(4f * tuck, lookYaw, 0);
        var neckBase = torso.localPosition + torso.localRotation * Vector3.up * Trunk[selected];
        var neckUp = Vector3.Slerp(torso.localRotation * Vector3.up,
            head.transform.localRotation * Vector3.up, .58f);
        head.transform.localPosition = neckBase + neckUp * (.066f + .020f * tuck);
        body.TrunkPose(torso.localPosition, torso.localRotation, Trunk[selected], tuck,
            head.transform.localPosition, neckUp, head.transform.localRotation * Vector3.up);

        for (int i = 0; i < 2; i++)
        {
            int side = i * 2 - 1;
            PoseLeg(i, side);
            // Palms are children of the rider. Undo the shared shift to keep contact.
            hands[i].localPosition -= shift;
            var palm = hands[i].position;
            // The humeral head sits inside the deltoid. Allow the shoulder
            // blade to slide forward as the chest turns away from the hand.
            var shoulderLocal = torso.localPosition + torso.localRotation * Shoulder(selected, side);
            float reachSide = Mathf.Clamp01(side * lookYaw / 105f);
            shoulderLocal += Vector3.forward * (.09f * reachSide);
            Vector3 gripLocal = filter.transform.InverseTransformPoint(palm);
            Vector3 reach = gripLocal - shoulderLocal;
            float distance = Mathf.Max(.001f, reach.magnitude);
            float upper = .365f + .07f * selected;
            float lower = .37f + .06f * selected; // includes the palm
            float along = Mathf.Min(upper, (distance * distance + upper * upper - lower * lower) / (2f * distance));
            float bend = Mathf.Sqrt(Mathf.Max(0f, upper * upper - along * along));
            Vector3 pole = new Vector3(side * Mathf.Lerp(1.25f,.72f,tuck), -1, -1 - tuck);
            Vector3 elbowLocal = shoulderLocal + reach.normalized * along
                + Vector3.ProjectOnPlane(pole, reach).normalized * bend;
            Vector3 wrist = Vector3.MoveTowards(gripLocal, elbowLocal, .055f);
            body.LimbPose(i + 2, shoulderLocal,
                elbowLocal, wrist);
        }
        body.Apply();
    }

    void PoseTorso(float pitch, float twist)
    {
        var rotation = Quaternion.Euler(pitch, twist, 0);
        float lean = Mathf.Sin(pitch * Mathf.Deg2Rad);
        // Roll the chest over the waist while leaving room for the front of the jacket.
        var offset = new Vector3(0, .225f * lean * lean, -.13f * lean);
        torso.localPosition = Hip + offset;
        torso.localRotation = rotation;
    }

    void PoseLeg(int i, int side)
    {
        // Rotate the seated leg vectors in the sagittal plane to preserve segment lengths.
        var hip = Hip + new Vector3(side * .135f, -.012f, .012f);
        var knee = hip + Quaternion.Euler(-6f * tuck - 3f * kneeSwing, 0, 0) *
            new Vector3(side * .385f, -.335f - .065f * selected, .345f);
        float shinSweep = 10f * tuck + 10f * shinSwing;
        var ankle = knee + Quaternion.Euler(shinSweep, 0, 0) *
            new Vector3(side * .04f, -.42f - .085f * selected, -.26f);
        body.LimbPose(i, hip, knee, ankle);
        var foot = boots[i];
        // Positive X pitches the toe down. Measure from the shin's sagittal
        // perpendicular so the ankle stays close to neutral without a stirrup.
        float shinPitch = Mathf.Atan2(knee.z - ankle.z, knee.y - ankle.y) * Mathf.Rad2Deg;
        float toeOut = Mathf.Lerp(16f, 8f, tuck) + 7f * bootSwing;
        foot.localRotation = Quaternion.Euler(shinPitch - 5f + 4f * bootSwing, side * toeOut, 0);
        foot.localPosition = ankle - foot.localRotation * (Vector3.up * .069f);
    }

    // The trunk and four limbs are one indexed surface. A 6 by 2 opening
    // has exactly 16 boundary vertices, matching the cross-section of a limb.
    sealed class Body
    {
        const int Columns = 24, Rows = 16, Sides = 16, Rings = 16;
        const int Bottom = Columns * Rows, Top = Bottom + 1;
        const int LimbStart = Top + 1, LimbSize = Sides * Rings + 1;
        readonly Vector3[] points = new Vector3[LimbStart + 4 * LimbSize];
        readonly Vector3[] smoothed;
        readonly Vector2[] trunkCircle = Circle(Columns), limbCircle = Circle(Sides);
        readonly int[,] rims = new int[4, Sides];
        readonly List<int>[] faces = { new List<int>(), new List<int>(), new List<int>() };
        readonly List<int> seam = new List<int>();
        readonly int[][] neighbours;
        public readonly Mesh mesh = new Mesh { name = "Rider body" };

        static Vector2[] Circle(int count)
        {
            var result = new Vector2[count];
            for (int i = 0; i < count; i++)
            {
                float a = i * 2f * Mathf.PI / count;
                result[i] = new Vector2(Mathf.Sin(a), Mathf.Cos(a));
            }
            return result;
        }

        public Body()
        {
            // Use quad edges only. Triangle diagonals bias the left and right
            // shoulder blends in opposite directions when the rider turns.
            var edges = new List<(int, int)>();
            void Quad(int mat, int a, int b, int c, int d)
            {
                var f = faces[mat];
                f.Add(a); f.Add(b); f.Add(c);
                f.Add(a); f.Add(c); f.Add(d);
                edges.Add((a,b)); edges.Add((b,c)); edges.Add((c,d)); edges.Add((d,a));
            }

            var cut = new bool[Bottom];
            for (int limb = 0; limb < 4; limb++)
            {
                bool leg = limb < 2;
                int row = leg ? 0 : 9;
                int col = limb % 2 == 0 ? 15 : 3;
                if (leg) col += limb == 0 ? 1 : -1;
                int first = row * Columns + col;
                for (int x = 0; x < 6; x++)
                    cut[first + x] = cut[first + Columns + x] = true;
                for (int i = 0; i < Sides; i++)
                {
                    int edge = i <= 6 ? i : i == 7 ? Columns + 6 :
                        i <= 14 ? 2 * Columns + 14 - i : Columns;
                    rims[limb, i] = first + edge;
                    seam.Add(first + edge);
                }
                int start = LimbStart + limb * LimbSize;
                for (int i = 0; i < Sides; i++)
                {
                    int j = (i + 1) % Sides;
                    Quad(leg ? 1 : 0, rims[limb,i], rims[limb,j], start+j, start+i);
                    for (int r = 0; r < Rings-1; r++)
                    {
                        int a = start + r * Sides;
                        if (r < 3) seam.Add(a + i);
                        Quad(leg ? (r < 8 ? 1 : 2) : 0, a+i, a+j, a+j+Sides, a+i+Sides);
                    }
                    int last = start + (Rings-1) * Sides;
                    var cap = faces[leg ? 2 : 0];
                    cap.Add(last+i); cap.Add(last+j); cap.Add(last+Sides);
                }
            }
            for (int i = 0; i < Columns; i++)
            {
                int j = (i+1) % Columns;
                faces[1].Add(Bottom); faces[1].Add(j); faces[1].Add(i);
                for (int r = 0; r < Rows-1; r++)
                {
                    int a = r * Columns;
                    if (!cut[a+i]) Quad(r < 5 ? 1 : r < 7 || r >= 13 ? 2 : 0,
                        a+i, a+j, a+j+Columns, a+i+Columns);
                }
                faces[2].Add(Bottom-Columns+i); faces[2].Add(Bottom-Columns+j); faces[2].Add(Top);
            }
            // Precompute the one-ring neighbours only for the shoulder and hip blends.
            smoothed = new Vector3[seam.Count];
            neighbours = new int[seam.Count][];
            var adjacent = new HashSet<int>();
            for (int k = 0; k < seam.Count; k++)
            {
                adjacent.Clear();
                foreach (var (a,b) in edges)
                {
                    if (a == seam[k]) adjacent.Add(b);
                    if (b == seam[k]) adjacent.Add(a);
                }
                neighbours[k] = new int[adjacent.Count];
                adjacent.CopyTo(neighbours[k]);
            }
            // Subdivide once across material boundaries. Share edge vertices
            // so lighting stays continuous across the waist, shoulders and hips.
            var ids = new Dictionary<(int,int),int>();
            var splits = new List<(int a,int b,int c,int d)>();
            int Split(int a, int b, int opposite)
            {
                var key = a < b ? (a,b) : (b,a);
                if (!ids.TryGetValue(key, out int index))
                {
                    index = splits.Count;
                    ids.Add(key,index);
                    splits.Add((a,b,opposite,opposite));
                }
                else splits[index] = (a,b,splits[index].c,opposite);
                return points.Length + index;
            }
            for (int i = 0; i < faces.Length; i++)
            {
                var refined = new List<int>(faces[i].Count * 4);
                void Triangle(int a, int b, int c)
                {
                    refined.Add(a); refined.Add(b); refined.Add(c);
                }
                for (int j = 0; j < faces[i].Count; j += 3)
                {
                    int a = faces[i][j], b = faces[i][j+1], c = faces[i][j+2];
                    int ab = Split(a,b,c), bc = Split(b,c,a), ca = Split(c,a,b);
                    Triangle(a,ab,ca); Triangle(b,bc,ab);
                    Triangle(c,ca,bc); Triangle(ab,bc,ca);
                }
                faces[i] = refined;
            }
            splitEdges = splits.ToArray();
            surface = new Vector3[points.Length + splits.Count];
            neighbourWeight = new float[points.Length];
            foreach (var e in splitEdges)
            {
                neighbourWeight[e.a]++;
                neighbourWeight[e.b]++;
            }
            for (int i = 0; i < points.Length; i++)
                if (neighbourWeight[i] > 0f) neighbourWeight[i] = .375f / neighbourWeight[i];
            mesh.MarkDynamic();
            mesh.vertices = surface;
            mesh.subMeshCount = faces.Length;
            for (int i = 0; i < faces.Length; i++) mesh.SetTriangles(faces[i], i);
            faces = null;
        }

        readonly (int a,int b,int c,int d)[] splitEdges;
        readonly Vector3[] surface;
        readonly float[] neighbourWeight;

        public void TrunkPose(Vector3 origin, Quaternion rotation, float height, float tuck, Vector3 headBase, Vector3 neckUp, Vector3 headUp)
        {
            // Roll the upper pelvis around the hip sockets while the seat stays planted.
            var roll = Quaternion.Euler(9f * tuck, 0f, 0f);
            points[Bottom] = Hip + new Vector3(0, -.185f, -.042f);
            Vector3 collar = origin + rotation * Vector3.up * height;
            Quaternion neck = Quaternion.FromToRotation(rotation * Vector3.up, neckUp) * rotation;
            // Carry the upper neck inside the jaw along the head axis, even in a deep tuck.
            Vector3 neckTop = headBase + headUp * .052f;
            points[Top] = neckTop + headUp * .032f;
            for (int i = 0; i < Columns; i++)
            {
                Vector3 radial = new Vector3(WaistWidth * trunkCircle[i].x, 0, WaistDepth * trunkCircle[i].y);
                Vector3 Chest(float h, float radius) => origin + rotation * (Vector3.up * h + radial * radius);
                void Row(int row, Vector3 v) => points[row * Columns + i] = v;
                Vector3 Pelvis(float h, float radius, float weight)
                {
                    Vector3 point = Vector3.up * h + radial * radius;
                    return Hip + Vector3.Lerp(point, roll * point, weight);
                }
                Row(0, Hip + new Vector3(0,-.17f,-.045f) + radial * .53f);
                Row(1, Hip + new Vector3(0,-.114f,-.036f) + radial * .90f);
                Row(2, Hip + new Vector3(0,.004f,-.018f) + radial * 1.17f);
                Row(3, Pelvis(.04f,1.15f,.3f) - Vector3.forward * .018f);
                Row(4, Pelvis(.085f,1.09f,.7f));
                Row(5, Pelvis(.115f,1.04f,1f));
                Row(6, Pelvis(.132f,1.04f,1f));
                Vector3 belt = Pelvis(BeltTop,1f,1f);
                Row(7, belt);
                float rear = Mathf.SmoothStep(0f, 1f, -trunkCircle[i].y) * tuck;
                Vector3 shoulder = Chest(.82f * height, 1.19f);
                Vector3 ribs = Vector3.Lerp(Chest(.69f * height,1.02f), Vector3.Lerp(belt, shoulder,.69f), rear);
                Vector3 waist = Vector3.Lerp(Chest(.26f,.91f), Vector3.Lerp(belt, shoulder,.31f), rear);
                // Short torsos have less room for the front fold above the belt.
                float fold = tuck * Mathf.InverseLerp(.73f, .54f, height);
                Row(8, Vector3.Lerp(waist, Vector3.Lerp(belt, ribs, .45f), fold));
                Row(9, ribs);
                Row(10, shoulder);
                Row(11, Chest(.965f * height,1.04f));
                Row(12, Chest(.985f * height,.82f));
                Row(13, Chest(height,.62f));
                Row(14, Vector3.Lerp(collar, neckTop, .52f) + neck * radial * .56f);
                Row(15, neckTop + neck * radial * .48f);
            }
        }

        public void LimbPose(int limb, Vector3 start, Vector3 joint, Vector3 end)
        {
            bool leg = limb < 2;
            int first = LimbStart + limb * LimbSize;
            Vector3 a = joint-start, b = end-joint;
            Vector3 u = a.normalized, v = b.normalized;
            // Fit the first ring to its opening, then transport the frame along the bend.
            Vector3 side = Vector3.zero;
            for (int i = 0; i < Sides; i++)
            {
                Vector3 p = points[rims[limb,i]] - start;
                side += p * limbCircle[i].x + Vector3.Cross(u,p) * limbCircle[i].y;
            }
            side = Vector3.ProjectOnPlane(side,u).normalized;
            void Ring(int row, Vector3 center, Vector3 tangent, float radius)
            {
                Vector3 x = Quaternion.FromToRotation(u,tangent) * side * radius;
                Vector3 y = Vector3.Cross(x,tangent);
                for (int i = 0; i < Sides; i++)
                    points[first + row*Sides+i] = center + x*limbCircle[i].x + y*limbCircle[i].y;
            }
            // The deltoid rounds over the humeral head outside the joint centre.
            Vector3 deltoid = leg ? Vector3.zero : Vector3.right * (limb == 2 ? -.084f : .084f);
            Ring(1, start + a * .32f + deltoid, u, leg ? .18f : .118f);
            for (int i = 0; i < Sides; i++)
            {
                var rim = points[rims[limb,i]];
                var next = points[first+Sides+i];
                Vector3 center = start + a * .32f + deltoid;
                Vector3 outward = (next - center).normalized;
                points[first+i] = Vector3.Lerp(rim, next, .48f) + outward * (leg ? .044f : .037f);
            }
            Ring(2, start + a * .48f + deltoid * .57f, u, leg ? .16f : .108f);
            Ring(3, start + a * .56f + deltoid * .32f, u, leg ? .151f : .103f);
            float bend = leg ? .36f : .29f;
            Vector3 before = joint - a * bend, after = joint + b * bend;
            for (int j = 0; j <= 4; j++)
            {
                float t = j * .25f;
                Vector3 p = Vector3.Lerp(before, joint, t), q = Vector3.Lerp(joint, after, t);
                Ring(4+j, Vector3.Lerp(p,q,t), Vector3.Slerp(u,v,t),
                    leg ? Mathf.Lerp(.137f,.119f,t) : .095f);
            }
            if (leg)
            {
                // Roll the leather out over the breeches, then taper into the ankle.
                Ring(9, joint + b * .365f, v, .146f);
                Ring(10, joint + b * .385f, v, .151f);
                Ring(11, joint + b * .455f, v, .148f);
                Ring(12, joint + b * .462f, v, .128f);
                Ring(13, joint + b * .57f, v, .124f);
                Ring(14, joint + b * .84f, v, .088f);
                Ring(15, end, v, .083f);
            }
            else
            {
                Ring(9, joint + b * .40f, v, .098f);
                Ring(10, joint + b * .51f, v, .097f);
                Ring(11, joint + b * .65f, v, .089f);
                Ring(12, joint + b * .80f, v, .074f);
                Ring(13, joint + b * .90f, v, .068f);
                Ring(14, joint + b * .94f, v, .071f);
                Ring(15, end, v, .07f);
            }
            points[first+Rings*Sides] = end + v*.045f;
        }

        public void Apply()
        {
            for (int pass = 0; pass < 7; pass++)
            {
                for (int i = 0; i < seam.Count; i++)
                {
                    Vector3 sum = Vector3.zero;
                    foreach (int j in neighbours[i]) sum += points[j];
                    smoothed[i] = Vector3.Lerp(points[seam[i]], sum / neighbours[i].Length, .52f);
                }
                for (int i = 0; i < seam.Count; i++) points[seam[i]] = smoothed[i];
            }
            for (int i = 0; i < points.Length; i++) surface[i] = points[i] * .625f;
            int next = points.Length;
            foreach (var e in splitEdges)
            {
                surface[e.a] += points[e.b] * neighbourWeight[e.a];
                surface[e.b] += points[e.a] * neighbourWeight[e.b];
                surface[next++] = (points[e.a] + points[e.b]) * .375f
                                + (points[e.c] + points[e.d]) * .125f;
            }
            mesh.vertices = surface;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
        }
    }


    void OnDisable() { lookYaw = 0f; restingSeatHeight = null; restingGrip = null; bodyMotion = Vector3.zero; if (filter) filter.gameObject.SetActive(false); }
    void OnEnable() { if (filter) filter.gameObject.SetActive(selected >= 0); }

    void OnDestroy()
    {
        if (filter) Destroy(filter.gameObject);
        if (body != null) Destroy(body.mesh);
        if (glove) Destroy(glove);
        if (boot) Destroy(boot);
        foreach (var helmet in helmets) if (helmet) Destroy(helmet);
        if (materials != null) foreach (var mat in materials) Destroy(mat);
    }

    internal void DrawRiderOptions(GUIStyle button,System.Action<Rect> checkHover)
    {
        if (!filter) return;
        for (int i = 0; i <= Labels.Length; i++)
        {
            int choice = i == Labels.Length ? -1 : i;
            var previous = GUI.backgroundColor;
            if (choice == selected) GUI.backgroundColor = new Color(.36f, 1f, .79f);
            string label = choice < 0 ? "No rider" : Labels[i];
            if (GUILayout.Button((choice == selected ? ">   " : "") + label, button, GUILayout.Height(72))) Select(choice);
            if (choice != selected && Event.current.type == EventType.Repaint) checkHover(GUILayoutUtility.GetLastRect());
            GUI.backgroundColor = previous;
        }
    }

    sealed class Shape
    {
        public const int Sides = 40;
        readonly List<Vector3> vertices = new List<Vector3>();
        readonly List<int>[] triangles = { new List<int>(), new List<int>(), new List<int>() };

        public void FlattenShoeBase(float height)
        {
            // Keep the toe and vamp above the bottom face of the sole.
            for (int i = 0; i < vertices.Count; i++)
            {
                var v = vertices[i];
                v.y = Mathf.Max(v.y, height);
                vertices[i] = v;
            }
        }

        public void Part(int material, Vector3 start, Vector3 end, float width, float depth,
            params (float height, float radius)[] rings)
        {
            var axis = end - start;
            var right = Vector3.ProjectOnPlane(Vector3.right, axis).normalized;
            var forward = Vector3.Cross(right, axis).normalized;
            var indices = triangles[material];
            int previous = vertices.Count;
            float previousRadius = 0;
            foreach (var ring in rings)
            {
                int first = vertices.Count;
                for (int col = 0; col < (ring.radius == 0 ? 1 : Sides); col++)
                {
                    float angle = col * 2f * Mathf.PI / Sides;
                    vertices.Add(start + axis * ring.height + ring.radius *
                        (right * (width * Mathf.Sin(angle)) + forward * (depth * Mathf.Cos(angle))));
                }
                // Neighbouring faces share vertices so RecalculateNormals smooths the silhouette.
                for (int col = 0; col < Sides && first > previous; col++)
                {
                    int next = (col + 1) % Sides;
                    if (previousRadius > 0)
                    {
                        indices.Add(previous + col);
                        indices.Add(previous + next);
                        indices.Add(ring.radius == 0 ? first : first + next);
                    }
                    if (ring.radius > 0)
                    {
                        indices.Add(previousRadius == 0 ? previous : previous + col);
                        indices.Add(first + next);
                        indices.Add(first + col);
                    }
                }
                previous = first;
                previousRadius = ring.radius;
            }
        }

        public void Oval(int mat, Vector3 p, float w, float h, float d) =>
            Part(mat, p-Vector3.up*h, p+Vector3.up*h, w, d, OvalProfile);

        static readonly (float, float)[] OvalProfile = MakeOval();
        static (float, float)[] MakeOval()
        {
            var rings = new (float, float)[21];
            for (int i = 1; i < 20; i++)
            {
                float angle = Mathf.PI * i / 20f;
                rings[i] = (.5f - .5f * Mathf.Cos(angle), Mathf.Sin(angle));
            }
            rings[20] = (1f, 0f);
            return rings;
        }

        public Mesh Finish(string label, int count)
        {
            var mesh = new Mesh { name = label, subMeshCount = count };
            mesh.SetVertices(vertices);
            for (int i = 0; i < count; i++) mesh.SetTriangles(triangles[i], i);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }

    static Mesh BuildHead(int style)
    {
        var shape = new Shape();
        float head = style == 0 ? .55f : style == 1 ? .46f : .40f;
        var face = Vector3.up*(head*.48f) + Vector3.forward*.035f;
        // Narrow the jaw below the cheekbones and set the chin forward.
        shape.Part(0, face + head * new Vector3(0,-.50f,.07f), face + head * new Vector3(0,.50f,-.07f),
            head*.435f,head*.46f,(0,0),(.022f,.32f),(.075f,.55f),(.17f,.76f),
            (.28f,.91f),(.40f,.98f),(.51f,1),(.64f,.96f),(.78f,.82f),(.92f,.52f),(1,0));
        var rim = face + Vector3.up*(head*.1f);
        shape.Part(1,rim,rim+Vector3.up*(head*.49f),head*.53f,head*.56f,
            (0,0),(0,.97f),(.18f,1),(.32f,.99f),(.47f,.95f),(.60f,.88f),(.72f,.78f),(.83f,.64f),(.91f,.5f),(.97f,.31f),(.993f,.16f),(1,0));
        shape.Oval(2,rim+Vector3.forward*(head*.39f),head*.455f,.021f,head*.40f);

        return shape.Finish("Helmet", 3);
    }
}
