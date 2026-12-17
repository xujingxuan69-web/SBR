using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

// Offline, normalized-time contact weights. Does not edit clips or the Animator controller.
internal static class HorseFootContactBaker
{
    private const string Folder = "Assets/Animator/Animations/";
    private const int Samples = 120;
    private static readonly string[] Feet = { "LeftFront", "RightFront", "LeftRear", "RightRear" };

    [MenuItem("Tools/Horse/Bake Ground Contacts")]
    public static void Bake()
    {
        var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Prefab/Character/Horse.prefab");
        var source = prefab.GetComponentsInChildren<Transform>(true).Single(t => t.name == "HorseApply");
        const string dataPath = Folder + "HorseFootContacts.asset";
        var data = AssetDatabase.LoadAssetAtPath<HorseFootContacts>(dataPath);
        if (!data) data = ScriptableObject.CreateInstance<HorseFootContacts>();
        var idle = AssetDatabase.LoadAssetAtPath<AnimationClip>(Folder + "Idle.anim");
        if (!idle || idle.length <= 0f) throw new InvalidOperationException("Missing or invalid horse Idle clip");
        data.idleDuration = idle.length;
        foreach (string name in new[] { "Run", "WalkForward" })
        {
            var clip = AssetDatabase.LoadAssetAtPath<AnimationClip>(Folder + name + ".anim");
            if (!clip || !clip.isLooping || clip.length <= 0)
                throw new InvalidOperationException($"Missing or non-looping horse clip {name}");

            var root = new GameObject("Contact preview") { hideFlags = HideFlags.HideAndDontSave };
            try
            {
                // Copy transforms only. Running gameplay, rig or spring components would bias the sample.
                CopyBones(source.Find("Armature"), root.transform);
                var bones = root.GetComponentsInChildren<Transform>(true);
                var hooves = Feet.Select(id => bones.Single(t => t.name == "Bone_" + id + "Foot")).ToArray();
                var points = Feet.Select(_ => new Vector3[Samples]).ToArray();
                for (int i = 0; i < Samples; i++)
                {
                    clip.SampleAnimation(root, clip.length * i / Samples);
                    for (int j = 0; j < Feet.Length; j++)
                        points[j][i] = root.transform.InverseTransformPoint(hooves[j].position);
                }
                var curves = new AnimationCurve[Feet.Length];
                var support = new HorseFootContacts.Support[Feet.Length];
                var touchdown = new Vector3[Feet.Length];
                for (int j = 0; j < Feet.Length; j++)
                {
                    curves[j] = Contact(points[j], clip, Feet[j], out int start, out int count);
                    // Midpoint of the continuous contact interval, including loops crossing frame zero.
                    float midpoint = (count - 1) * 0.5f;
                    int first = (start + Mathf.FloorToInt(midpoint)) % Samples;
                    Vector3 stance = Vector3.Lerp(points[j][first], points[j][(first + 1) % Samples], midpoint % 1f);
                    float referencePhase = Mathf.Repeat((start + midpoint) / Samples, 1f);
                    if (curves[j].Evaluate(referencePhase) <= 0f)
                        throw new InvalidOperationException($"Stance outside contact interval for {name}/{Feet[j]}");
                    // Half-open contact window: strike to first non-contact sample.
                    touchdown[j] = prefab.transform.InverseTransformPoint(source.TransformPoint(points[j][start]));
                    Vector3 liftOff = prefab.transform.InverseTransformPoint(
                        source.TransformPoint(points[j][(start + count) % Samples]));
                    // Undo in-place motion over the flight window and normalize the
                    // resulting forward path between lift-off and the next touchdown.
                    int swing = Samples - count;
                    float stride = (touchdown[j].z - liftOff.z) * Samples / count;
                    if (swing <= 0 || stride <= 0f) throw new InvalidOperationException($"Invalid stride {name}/{Feet[j]}");
                    var flight = new float[swing + 1];
                    for (int k = 1; k < swing; k++)
                    {
                        Vector3 local = points[j][(start + count + k) % Samples];
                        float z = prefab.transform.InverseTransformPoint(source.TransformPoint(local)).z;
                        flight[k] = Mathf.Clamp01((z - liftOff.z) / stride + k / (float)Samples);
                    }
                    flight[swing] = 1f;
                    support[j] = new HorseFootContacts.Support
                    {
                        position = prefab.transform.InverseTransformPoint(source.TransformPoint(stance)),
                        flight = flight,
                        strikeToStance = midpoint / Samples,
                        strikePhase = start / (float)Samples,
                        stanceSeconds = count * clip.length / Samples,
                        forwardDelta = liftOff.z - touchdown[j].z,
                        cycleDistance = Vector3.ProjectOnPlane(liftOff - touchdown[j], Vector3.up).magnitude *
                            Samples / count
                    };
                }
                // Rune's per-leg cycle estimate uses horizontal slide divided by stance duty.
                var gait = new HorseFootContacts.Gait
                {
                    clip = clip, weights = curves, cycleDuration = clip.length,
                    cycleDistance = support.Average(foot => foot.cycleDistance)
                };
                if (!(gait.CycleSpeed > 0f) || float.IsInfinity(gait.CycleSpeed))
                    throw new InvalidOperationException($"Invalid cycle speed for {name}");
                Debug.Log($"[HorseCycle] {name} distance={gait.cycleDistance:F3}m duration={gait.cycleDuration:F3}s speed={gait.CycleSpeed:F3}m/s");
                if (name == "Run") { data.run = gait; data.runTouchdown = touchdown; data.runSupport = support; }
                else { data.walk = gait; data.walkTouchdown = touchdown; data.walkSupport = support; }
                string path = Folder + name + "Contacts.anim";
                var result = AssetDatabase.LoadAssetAtPath<AnimationClip>(path);
                if (!result)
                {
                    result = new AnimationClip { frameRate = Samples };
                    AssetDatabase.CreateAsset(result, path);
                }
                for (int j = 0; j < Feet.Length; j++)
                {
                    var binding = EditorCurveBinding.FloatCurve("", typeof(Animator), Feet[j] + "Contact");
                    AnimationUtility.SetEditorCurve(result, binding, curves[j]);
                }
                var settings = AnimationUtility.GetAnimationClipSettings(result);
                settings.loopTime = true;
                settings.stopTime = 1f;
                AnimationUtility.SetAnimationClipSettings(result, settings);
                EditorUtility.SetDirty(result);
                AssetDatabase.SaveAssetIfDirty(result);
            }
            finally { UnityEngine.Object.DestroyImmediate(root); }
        }
        if (data.run.CycleSpeed <= data.walk.CycleSpeed)
            throw new InvalidOperationException("Run cycle speed must exceed WalkForward cycle speed");
        if (!AssetDatabase.Contains(data)) AssetDatabase.CreateAsset(data, dataPath);
        EditorUtility.SetDirty(data);
        AssetDatabase.SaveAssetIfDirty(data);
    }

    private static void CopyBones(Transform from, Transform parent)
    {
        var bone = new GameObject(from.name) { hideFlags = HideFlags.HideAndDontSave }.transform;
        bone.SetParent(parent, false);
        bone.localPosition = from.localPosition;
        bone.localRotation = from.localRotation;
        bone.localScale = from.localScale;
        foreach (Transform child in from) CopyBones(child, bone);
    }

    private static AnimationCurve Contact(Vector3[] p, AnimationClip clip, string foot, out int start, out int longest)
    {
        // Each of these two cycles contains one stride per hoof. Reject secondary toe sweeps.
        float floor = p.Min(v => v.y);
        start = 0;
        longest = 0;
        int run = 0;
        for (int i = 0; i < Samples * 2; i++)
        {
            float speed = (p[(i + 1) % Samples].z - p[(i + Samples - 1) % Samples].z)
                          * Samples / (2f * clip.length);
            run = p[i % Samples].y <= floor + 0.06f && speed < -0.35f ? run + 1 : 0;
            if (run <= longest) continue;
            longest = run;
            start = (i + 1 - run) % Samples;
        }
        if (longest < 4 || longest >= Samples)
            throw new InvalidOperationException($"Invalid contact interval for {clip.name}/{foot}");

        var curve = new AnimationCurve();
        float ramp = Mathf.Min(0.035f * Samples / clip.length, longest / 2f);
        for (int i = 0; i <= Samples; i++)
        {
            float phase = (i + Samples - start) % Samples + 0.5f;
            float edge = Mathf.Min(phase, longest - phase);
            // Keep the zero just before touchdown, including windows crossing the loop seam.
            if (i != 0 && i != Samples && phase < Samples - 1f && (edge < -1f || edge > ramp + 1f)) continue;
            curve.AddKey(i / (float)Samples, Mathf.SmoothStep(0f, 1f, edge / ramp));
        }
        for (int key = 0; key < curve.length; key++)
        {
            AnimationUtility.SetKeyLeftTangentMode(curve, key, AnimationUtility.TangentMode.Linear);
            AnimationUtility.SetKeyRightTangentMode(curve, key, AnimationUtility.TangentMode.Linear);
        }
        Debug.Log($"[HorseContact] {clip.name} {foot} start={start} frames={longest}/{Samples}");
        return curve;
    }
}

