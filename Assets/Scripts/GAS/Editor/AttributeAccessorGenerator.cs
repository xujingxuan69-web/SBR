using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Callbacks;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using SBR.GAS.AttributeSystem.Components;
using SBR.GAS.AttributeSystem.ScriptableObjects;

namespace SBR.GAS.AttributeSystem.EditorTools
{
    [InitializeOnLoad]
    internal static class AttributeAccessorGenerator
    {
        private const string OutputPath = "Assets/Scripts/GAS/AttributeSystem/Components/AttributeSystemBehaviour.Generated.cs";
        private static readonly HashSet<string> Keywords = new HashSet<string>(new[]
        {
            "abstract", "as", "base", "bool", "break", "byte", "case", "catch", "char", "checked", "class",
            "const", "continue", "decimal", "default", "delegate", "do", "double", "else", "enum", "event",
            "explicit", "extern", "false", "finally", "fixed", "float", "for", "foreach", "goto", "if",
            "implicit", "in", "int", "interface", "internal", "is", "lock", "long", "namespace", "new",
            "null", "object", "operator", "out", "override", "params", "private", "protected", "public",
            "readonly", "ref", "return", "sbyte", "sealed", "short", "sizeof", "stackalloc", "static",
            "string", "struct", "switch", "this", "throw", "true", "try", "typeof", "uint", "ulong",
            "unchecked", "unsafe", "ushort", "using", "virtual", "void", "volatile", "while"
        }, StringComparer.Ordinal);

        private static readonly HashSet<string> ReservedMembers = new HashSet<string>(new[]
        {
            "PreAttributeChange", "PostAttributeChange", "Attributes", "AttributeValues", "Init",
            "BindGeneratedAttribute", "ResetGeneratedAttributeBindings", "GetAttributeIndexCache",
            "TryAddModifierToAttribute", "HasAttribute", "AddAttribute", "UpdateAttributeValues",
            "TryGetAttributeValue", "SetAttributeBaseValue", "SetAttributeValue", "ResetAllAttributes",
            "ResetAttributeModifiers", "name", "enabled", "isActiveAndEnabled", "gameObject", "transform",
            "tag", "hideFlags"
        }, StringComparer.Ordinal);

        static AttributeAccessorGenerator() => EditorApplication.delayCall += Generate;

        internal static void Schedule() => EditorApplication.delayCall += Generate;

        [MenuItem("Tools/SBR GAS/Regenerate Attribute Accessors")]
        private static void Generate()
        {
            var attributes = AssetDatabase.FindAssets("t:AttributeSO")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<AttributeSO>)
                .Where(asset => asset != null)
                .OrderBy(asset => asset.name, StringComparer.Ordinal)
                .ToArray();

            if (!ValidateNames(attributes, out var error))
            {
                Debug.LogError(error);
                return;
            }

            string source = BuildSource(attributes);
            string output = Path.GetFullPath(Path.Combine(Application.dataPath, "..", OutputPath));
            Directory.CreateDirectory(Path.GetDirectoryName(output));
            if (File.Exists(output) && File.ReadAllText(output) == source)
                return;

            File.WriteAllText(output, source, new UTF8Encoding(false));
            AssetDatabase.ImportAsset(OutputPath);
        }

        internal static bool ValidateNames(AttributeSO[] attributes, out string error)
        {
            var duplicate = attributes.GroupBy(asset => asset.name, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault(group => group.Count() > 1);
            if (duplicate != null)
            {
                error = $"AttributeSO asset names must be unique. Duplicate name: '{duplicate.Key}'.";
                return false;
            }

            var invalid = attributes.FirstOrDefault(asset => !IsIdentifier(asset.name) || Keywords.Contains(asset.name));
            if (invalid != null)
            {
                error = $"AttributeSO name '{invalid.name}' is not a valid C# identifier or is a reserved keyword.";
                return false;
            }

            var collision = attributes.FirstOrDefault(asset => ReservedMembers.Contains(asset.name));
            if (collision != null)
            {
                error = $"AttributeSO name '{collision.name}' conflicts with an existing AttributeSystemBehaviour member.";
                return false;
            }

            error = null;
            return true;
        }

        private static bool IsIdentifier(string value)
        {
            if (string.IsNullOrEmpty(value) || (value[0] != '_' && !char.IsLetter(value[0]))) return false;
            for (int i = 1; i < value.Length; i++)
                if (value[i] != '_' && !char.IsLetterOrDigit(value[i])) return false;
            return true;
        }

        private static string BuildSource(AttributeSO[] attributes)
        {
            var source = new StringBuilder();
            source.AppendLine("// <auto-generated />");
            source.AppendLine("using SBR.GAS.AttributeSystem.ScriptableObjects;");
            source.AppendLine("namespace SBR.GAS.AttributeSystem.Components");
            source.AppendLine("{");
            source.AppendLine("    public partial class AttributeSystemBehaviour");
            source.AppendLine("    {");
            foreach (var attribute in attributes)
                source.AppendLine($"        private AttributeSO _generated_{attribute.name};\n        public AttributeSO {attribute.name} => _generated_{attribute.name};");

            source.AppendLine("        partial void BindGeneratedAttributeAccessor(AttributeSO attribute)");
            source.AppendLine("        {");
            source.AppendLine("            if (attribute == null) return;");
            foreach (var attribute in attributes)
                source.AppendLine($"            if (attribute.name == \"{attribute.name}\") {{ _generated_{attribute.name} = attribute; return; }}");
            source.AppendLine("        }");
            source.AppendLine("        partial void ClearGeneratedAttributeAccessors()");
            source.AppendLine("        {");
            foreach (var attribute in attributes)
                source.AppendLine($"            _generated_{attribute.name} = null;");
            source.AppendLine("        }");
            source.AppendLine("    }");
            source.AppendLine("}");
            return source.ToString();
        }
    }

    internal sealed class AttributeAccessorBuildValidator : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            var attributes = AssetDatabase.FindAssets("t:AttributeSO")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Select(AssetDatabase.LoadAssetAtPath<AttributeSO>)
                .Where(asset => asset != null)
                .ToArray();
            if (!AttributeAccessorGenerator.ValidateNames(attributes, out var error))
                throw new BuildFailedException(error);
        }
    }

    internal sealed class AttributeAssetPostprocessor : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Concat(deleted).Concat(moved).Concat(movedFrom)
                .Any(path => path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase)))
                AttributeAccessorGenerator.Schedule();
        }
    }

    [CustomEditor(typeof(StatsInitializer))]
    internal sealed class StatsInitializerValidationEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var initializer = (StatsInitializer)target;
            if (initializer.AttributeSystem == null)
                EditorGUILayout.HelpBox("Assign an AttributeSystemBehaviour. It may be on a different GameObject.", MessageType.Error);
        }
    }

    [CustomEditor(typeof(AttributeSystemBehaviour))]
    internal sealed class AttributeSystemValidationEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            var system = (AttributeSystemBehaviour)target;
            if (system.GetComponents<AttributeSystemBehaviour>().Length > 1)
                EditorGUILayout.HelpBox("Only one AttributeSystemBehaviour is allowed on a GameObject.", MessageType.Error);
            if (!system.gameObject.scene.IsValid()) return;

            var initializers = Resources.FindObjectsOfTypeAll<StatsInitializer>()
                .Where(item => item != null && item.gameObject.scene == system.gameObject.scene && item.AttributeSystem == system)
                .ToArray();
            if (initializers.Length == 0)
                EditorGUILayout.HelpBox("No StatsInitializer references this AttributeSystemBehaviour.", MessageType.Error);
            else if (initializers.Length > 1)
                EditorGUILayout.HelpBox("More than one StatsInitializer references this AttributeSystemBehaviour.", MessageType.Error);
        }
    }
}

