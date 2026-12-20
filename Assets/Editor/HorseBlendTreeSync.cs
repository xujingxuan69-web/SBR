using System;
using System.Linq;
using SBR.GAS.AttributeSystem.ScriptableObjects;
using UnityEditor;
using UnityEditor.Animations;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

// Horse_AC is shared. Bake the horse's initial stats before the controller is loaded by a player.
[InitializeOnLoad]
internal sealed class HorseBlendTreeSync : AssetPostprocessor, IPreprocessBuildWithReport
{
    const string StatsPath = "Assets/ScriptObjects/GAS/InitializeStats/HorseInitStats.asset";
    const string ControllerPath = "Assets/Animator/AC/Horse_AC.controller";

    static HorseBlendTreeSync()
    {
        EditorApplication.playModeStateChanged += state =>
        {
            if (state == PlayModeStateChange.ExitingEditMode) Sync();
        };
    }

    static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] oldPaths)
    {
        if (Array.IndexOf(imported, StatsPath) >= 0)
            EditorApplication.delayCall += () =>
            {
                if (!EditorApplication.isPlayingOrWillChangePlaymode) Sync();
            };
    }

    public int callbackOrder => 0;
    public void OnPreprocessBuild(BuildReport report)
    {
        if (!Sync()) throw new BuildFailedException("Horse_AC threshold synchronization failed.");
    }

    static bool Sync()
    {
        var stats = AssetDatabase.LoadAssetAtPath<InitializeStatsSO>(StatsPath);
        if (!stats || stats.Stats == null) return Fail("Missing HorseInitStats.");
        float Read(string key) => stats.Stats.FirstOrDefault(s => s.Attribute && s.Attribute.name == key).Value;
        float walk = Read("SpeedForwardMinLimit");
        float run = Read("SpeedForwardMaxLimit");
        if (!(walk > 0 && run > walk && !float.IsInfinity(run)))
            return Fail("Expected 0 < SpeedForwardMinLimit < SpeedForwardMaxLimit in HorseInitStats.");

        var tree = AssetDatabase.LoadAllAssetsAtPath(ControllerPath).OfType<BlendTree>()
            .FirstOrDefault(t => t.blendParameter == "GroundSpeed" && t.blendType == BlendTreeType.Simple1D);
        if (!tree) return Fail("Missing GroundSpeed Blend Tree in Horse_AC.");
        var children = tree.children;
        string[] names = { "Idle", "WalkForward", "Run" };
        float[] thresholds = { 0f, walk, run };
        if (children.Length != names.Length) return Fail("Unexpected GroundSpeed motion count.");
        bool changed = tree.useAutomaticThresholds || tree.minThreshold != 0 || tree.maxThreshold != run;
        for (int i = 0; i < children.Length; i++)
        {
            if (!children[i].motion || children[i].motion.name != names[i])
                return Fail("Expected Idle, WalkForward, Run in GroundSpeed.");
            changed |= children[i].threshold != thresholds[i];
            children[i].threshold = thresholds[i];
        }
        if (!changed) return true;
        tree.useAutomaticThresholds = false;
        tree.minThreshold = 0;
        tree.maxThreshold = run;
        tree.children = children;
        EditorUtility.SetDirty(tree);
        AssetDatabase.SaveAssetIfDirty(tree);
        return true;
    }

    static bool Fail(string message)
    {
        Debug.LogError("[HorseBlendTreeSync] " + message);
        return false;
    }
}
