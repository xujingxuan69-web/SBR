using System.Collections.Generic;
using UnityEngine;

// HorseOval only. The preview never adds components to the horse or its rig.
[DefaultExecutionOrder(11000)]
public sealed class HorseRiderPreview : MonoBehaviour
{
    [SerializeField] Transform horse;
    static readonly string[] Labels = { "Compact    /    4 heads", "Stylized    /    5.5 heads", "Classic    /    7 heads" };
    readonly (Mesh legs, Mesh jacket, Mesh helmet)[] models = new (Mesh, Mesh, Mesh)[3];
    Horse mount;
    MeshFilter torso, head;
    float tuck;
    float kneeSwing, shinSwing, bootSwing;
    Vector3? restingGrip;
    Vector3 bodyMotion;
    float? restingSeatHeight;
    Material[] materials;
    MeshFilter filter;
    Transform[] bones;
    Matrix4x4[] bind;
    readonly Transform[] upper = new Transform[2], lower = new Transform[2], hands = new Transform[2];
    readonly Transform[] thighs = new Transform[2], calves = new Transform[2], boots = new Transform[2];
    Mesh sleeve, glove, thigh, calf, boot;
    static readonly float[] Trunk = { .54f, .73f, .86f };
    static readonly Vector3 Hip = new Vector3(0, .135f, 0);
    static Vector3 Shoulder(int style, int side) => new Vector3(.29f * side, .8f * Trunk[style], 0);
    int selected = 2;
    bool expanded;

    void Start()
    {
        mount = horse ? horse.GetComponent<Horse>() : null;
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
        torso = Attach("Torso", null, materials).GetComponent<MeshFilter>();
        torso.transform.localPosition = Hip;
        head = Attach("Head", null, materials).GetComponent<MeshFilter>();
        var builder = new Shape();
        builder.Part(0, Vector3.zero, Vector3.forward, .115f, .115f,
            (-.08f,0),(-.04f,.81f),(.08f,1),(.65f,.88f),(.94f,.83f),(1.06f,.66f),(1.12f,0));
        sleeve = builder.Finish("Sleeve", 1);
        builder = new Shape();
        builder.Oval(0, Vector3.zero, .094f, .075f, .13f);
        glove = builder.Finish("Glove", 1);

        builder = new Shape();
        builder.Part(0, Vector3.zero, Vector3.forward, .17f, .18f,
            (-.12f,0),(0,.9f),(.25f,1),(.66f,.84f),(.96f,.74f),(1.12f,.55f),(1.18f,0));
        thigh = builder.Finish("Thigh", 1);
        builder = new Shape();
        builder.Part(0, Vector3.zero, Vector3.forward, .115f, .134f,
            (-.08f,0),(0,.94f),(.16f,.88f),(.18f,0));
        builder.Part(1, Vector3.zero, Vector3.forward, .115f, .134f,
            (.12f,0),(.12f,1.05f),(.18f,1.05f),(.19f,.98f),(.38f,1),(.8f,.72f),(1,.75f),(1.08f,0));
        calf = builder.Finish("Boot shaft", 2);
        builder = new Shape();
        builder.Part(0, Vector3.back*.115f, Vector3.forward*.31f, .098f,.082f,
            (0,0),(.06f,.91f),(.29f,1),(.58f,.91f),(.86f,.84f),(.97f,.59f),(1,0));
        builder.Oval(0, new Vector3(0,.055f,.025f),.087f,.114f,.13f);
        builder.Part(1, new Vector3(0,-.1f,.094f), new Vector3(0,-.068f,.094f),.099f,.216f,
            (0,0),(0,.96f),(.6f,1),(1,.97f),(1,0));
        builder.Part(1, new Vector3(0,-.135f,-.042f), new Vector3(0,-.095f,-.042f),
            .078f,.078f,(0,0),(0,.92f),(1,1),(1,0));
        boot = builder.Finish("Riding boot", 2);
        for (int i = 0; i < 2; i++)
        {
            thighs[i] = Attach("Thigh", thigh, materials[1]);
            calves[i] = Attach("Lower leg", calf, materials[1], materials[2]);
            boots[i] = Attach("Boot", boot, materials[2], materials[1]);
            upper[i] = Attach("Upper arm", sleeve, materials[0]);
            lower[i] = Attach("Forearm", sleeve, materials[0]);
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
        if (!models[choice].legs) models[choice] = Build(choice);
        filter.sharedMesh = models[choice].legs;
        torso.sharedMesh = models[choice].jacket;
        head.sharedMesh = models[choice].helmet;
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
        torso.transform.localRotation = Quaternion.Euler(55f * tuck + flex, 0, 0);
        head.transform.localPosition = Hip + torso.transform.localRotation *
            (Vector3.up * (Trunk[selected] + .055f));
        head.transform.rotation = Quaternion.Slerp(filter.transform.rotation, horse.rotation, .75f)
            * Quaternion.Euler(4f * tuck, 0, 0);

        for (int i = 0; i < 2; i++)
        {
            int side = i * 2 - 1;
            PoseLeg(i, side);
            // Palms are children of the rider. Undo the shared shift to keep contact.
            hands[i].localPosition -= shift;
            var palm = hands[i].position;
            var start = torso.transform.TransformPoint(Shoulder(selected, side));
            var reach = palm - start;
            var bend = Vector3.ProjectOnPlane(filter.transform.TransformDirection(
                new Vector3(side * Mathf.Lerp(.6f, .24f, tuck), -1, -1 - tuck)), reach).normalized;
            float length = (.315f + selected * .06f) * scale;
            float offset = Mathf.Sqrt(Mathf.Max(.0025f * scale * scale, length * length - .25f * reach.sqrMagnitude));
            var elbow = start + reach * .5f + bend * offset;
            Aim(upper[i], start, elbow, up);
            Aim(lower[i], elbow, Vector3.MoveTowards(palm, elbow, .085f * scale), up);
        }
    }

    void PoseLeg(int i, int side)
    {
        // Rotate the seated leg vectors in the sagittal plane to preserve segment lengths.
        var hip = new Vector3(side * .19f, .13f, 0);
        var knee = hip + Quaternion.Euler(-6f * tuck - 3f * kneeSwing, 0, 0) *
            new Vector3(side * .355f, -.35f - .065f * selected, .34f);
        float shinSweep = 10f * tuck + 10f * shinSwing;
        var ankle = knee + Quaternion.Euler(shinSweep, 0, 0) *
            new Vector3(side * .04f, -.42f - .085f * selected, -.26f);
        PoseSegment(thighs[i], hip, knee);
        PoseSegment(calves[i], knee, ankle);
        var foot = boots[i];
        // Positive X pitches the toe down. Measure from the shin's sagittal
        // perpendicular so the ankle stays close to neutral without a stirrup.
        float shinPitch = Mathf.Atan2(knee.z - ankle.z, knee.y - ankle.y) * Mathf.Rad2Deg;
        float toeOut = Mathf.Lerp(16f, 8f, tuck) + 7f * bootSwing;
        foot.localRotation = Quaternion.Euler(shinPitch - 5f + 4f * bootSwing, side * toeOut, 0);
        foot.localPosition = ankle - foot.localRotation * (Vector3.up * .069f);
    }

    static void PoseSegment(Transform segment, Vector3 start, Vector3 end)
    {
        var axis = end - start;
        segment.localPosition = start;
        segment.localRotation = Quaternion.LookRotation(axis, Vector3.forward);
        segment.localScale = new Vector3(1, 1, axis.magnitude);
    }

    static void Aim(Transform arm, Vector3 start, Vector3 end, Vector3 up)
    {
        arm.SetPositionAndRotation(start, Quaternion.LookRotation(end - start, up));
        arm.localScale = new Vector3(1, 1, Vector3.Distance(start, end) / arm.parent.lossyScale.x);
    }

    void OnDisable() { restingSeatHeight = null; restingGrip = null; bodyMotion = Vector3.zero; if (filter) filter.gameObject.SetActive(false); }
    void OnEnable() { if (filter) filter.gameObject.SetActive(selected >= 0); }

    void OnDestroy()
    {
        if (filter) Destroy(filter.gameObject);
        if (sleeve) Destroy(sleeve);
        if (glove) Destroy(glove);
        if (thigh) Destroy(thigh);
        if (calf) Destroy(calf);
        if (boot) Destroy(boot);
        foreach (var model in models)
        {
            if (model.legs) Destroy(model.legs);
            if (model.jacket) Destroy(model.jacket);
            if (model.helmet) Destroy(model.helmet);
        }
        if (materials != null) foreach (var mat in materials) Destroy(mat);
    }

    void OnGUI()
    {
        if (!filter) return;
        float width = Mathf.Min(236, Screen.width - 24);
        GUILayout.BeginArea(new Rect(Screen.width - width - 12, 12, width, 222));
        if (GUILayout.Button((expanded ? "-   " : "+   ") + "RIDER    /    " +
            (selected < 0 ? "Off" : Labels[selected]), GUILayout.Height(34))) expanded = !expanded;
        if (expanded)
        {
            GUILayout.BeginVertical(GUI.skin.box);
            for (int i = 0; i <= Labels.Length; i++)
            {
                int choice = i == Labels.Length ? -1 : i;
                var previous = GUI.backgroundColor;
                if (choice == selected) GUI.backgroundColor = new Color(.36f, 1f, .79f);
                string label = choice < 0 ? "No rider" : Labels[i];
                if (GUILayout.Button((choice == selected ? ">   " : "") + label, GUILayout.Height(34))) Select(choice);
                GUI.backgroundColor = previous;
            }
            GUILayout.EndVertical();
        }
        GUILayout.EndArea();
    }

    sealed class Shape
    {
        const int Sides = 24;
        readonly List<Vector3> vertices = new List<Vector3>();
        readonly List<int>[] triangles = { new List<int>(), new List<int>(), new List<int>() };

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
            Part(mat, p-Vector3.up*h, p+Vector3.up*h, w, d,
                (0,0),(.017f,.259f),(.067f,.5f),(.146f,.707f),(.25f,.866f),(.371f,.966f),
                (.5f,1),(.629f,.966f),(.75f,.866f),(.854f,.707f),(.933f,.5f),(.983f,.259f),(1,0));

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

    static (Mesh legs, Mesh jacket, Mesh helmet) Build(int style)
    {
        var shape = new Shape();
        float head = style == 0 ? .55f : style == 1 ? .46f : .40f;
        float trunk = Trunk[style];
        Vector3 Chest(float height) => Vector3.up * height;
        shape.Part(0,Vector3.zero,Chest(trunk),.34f,.215f,(0,0),(0,.86f),(.3f,.76f),(.78f,1),(.91f,.94f),(1,.52f),(1,0));
        shape.Part(2,Chest(.04f),Chest(.12f),.29f,.202f,(0,0),(0,1),(1,.98f),(1,0));
        shape.Oval(2,Chest(trunk),.202f,.105f,.18f);
        foreach (int side in new[] {-1,1})
            shape.Oval(0,Shoulder(style, side),.135f,.14f,.13f);
        var jacket = shape.Finish("Jacket", 3);

        shape = new Shape();
        var face = Vector3.up*(head*.48f) + Vector3.forward*.035f;
        shape.Oval(0,face,head*.45f,head*.5f,head*.47f);
        var rim = face + Vector3.up*(head*.1f);
        shape.Part(1,rim,rim+Vector3.up*(head*.49f),head*.53f,head*.56f,
            (0,0),(0,.97f),(.2f,1),(.55f,.91f),(.83f,.64f),(.97f,.32f),(1,0));
        shape.Oval(2,rim+Vector3.forward*(head*.39f),head*.45f,.035f,head*.4f);

        var helmet = shape.Finish("Helmet", 3);

        shape = new Shape();
        shape.Oval(1,Hip,.32f,.185f,.24f);
        return (shape.Finish(Labels[style], 3), jacket, helmet);
    }
}
