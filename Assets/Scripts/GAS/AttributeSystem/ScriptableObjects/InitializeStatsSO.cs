using System;
using System.Collections.Generic;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
using System.Reflection;
#endif

namespace SBR.GAS.AttributeSystem.ScriptableObjects
{
    [CreateAssetMenu(fileName = "InitStats", menuName = "SBR/GAS/Attributes/Initialize Stats")]
    public class InitializeStatsSO : ScriptableObject
    {
#if UNITY_EDITOR
        [SerializeField] private InitializeStatsSO inheritInitStats;
        [SerializeField, HideInInspector] private AttributeWithValue[] inheritStatsEditorView = Array.Empty<AttributeWithValue>();
        [SerializeField, HideInInspector] private AttributeWithValue[] nonInheritedStatsEditorView = Array.Empty<AttributeWithValue>();
#endif
        [field: SerializeField]
        public AttributeWithValue[] Stats { get; private set; }

#if UNITY_EDITOR
        internal InitializeStatsSO InheritInitStats => inheritInitStats;

        private void OnValidate()
        {
            if (inheritInitStats == this || (inheritInitStats != null && inheritInitStats.inheritInitStats != null))
            {
                inheritInitStats = null;
                InitializeInherit();
                return;
            }

        }

        internal void InitializeInherit()
        {
            var merged = new List<AttributeWithValue>();
            if (Stats != null)
            {
                foreach (var stat in Stats)
                {
                    if (!stat.IsInherited)
                        merged.Add(stat);
                }
            }

            var attributes = new HashSet<AttributeSO>();
            foreach (var stat in merged)
            {
                if (stat.Attribute != null)
                    attributes.Add(stat.Attribute);
            }

            if (inheritInitStats != null)
            {
                foreach (var parentStat in inheritInitStats.Stats ?? Array.Empty<AttributeWithValue>())
                {
                    if (parentStat.Attribute == null || !attributes.Add(parentStat.Attribute))
                        continue;

                    var inherited = new AttributeWithValue(parentStat.Attribute, parentStat.Value);
                    inherited.SetInherited();
                    merged.Add(inherited);
                }
            }

            Stats = Normalize(merged);
        }

        internal void ResetInheritedValues(HashSet<AttributeSO> selectedAttributes)
        {
            if (inheritInitStats == null || selectedAttributes == null || selectedAttributes.Count == 0)
                return;

            var parentValues = new Dictionary<AttributeSO, float>();
            foreach (var stat in inheritInitStats.Stats ?? Array.Empty<AttributeWithValue>())
            {
                if (stat.Attribute != null && !parentValues.ContainsKey(stat.Attribute))
                    parentValues.Add(stat.Attribute, stat.Value);
            }

            var stats = Stats ?? Array.Empty<AttributeWithValue>();
            for (int i = 0; i < stats.Length; i++)
            {
                var stat = stats[i];
                if (stat.IsInherited && selectedAttributes.Contains(stat.Attribute)
                    && parentValues.TryGetValue(stat.Attribute, out float parentValue))
                {
                    stat.Value = parentValue;
                    stats[i] = stat;
                }
            }

            Stats = stats;
        }

        internal void RestoreMissingInheritedStats(HashSet<AttributeSO> selectedAttributes)
        {
            if (inheritInitStats == null || selectedAttributes == null || selectedAttributes.Count == 0)
                return;

            var stats = new List<AttributeWithValue>(Stats ?? Array.Empty<AttributeWithValue>());
            var existingAttributes = new HashSet<AttributeSO>();
            foreach (var stat in stats)
            {
                if (stat.Attribute != null)
                    existingAttributes.Add(stat.Attribute);
            }

            foreach (var parentStat in inheritInitStats.Stats ?? Array.Empty<AttributeWithValue>())
            {
                if (parentStat.Attribute == null || !selectedAttributes.Contains(parentStat.Attribute)
                    || !existingAttributes.Add(parentStat.Attribute))
                    continue;

                var inherited = new AttributeWithValue(parentStat.Attribute, parentStat.Value);
                inherited.SetInherited();
                stats.Add(inherited);
            }

            Stats = stats.ToArray();
        }

        internal bool NormalizeStats()
        {
            if (Stats == null)
            {
                Stats = Array.Empty<AttributeWithValue>();
                return true;
            }

            var normalized = Normalize(Stats);
            if (HasSameStats(Stats, normalized))
                return false;

            Stats = normalized;
            return true;
        }

        private static bool HasSameStats(AttributeWithValue[] left, AttributeWithValue[] right)
        {
            if (left.Length != right.Length)
                return false;

            for (int i = 0; i < left.Length; i++)
            {
                if (left[i].Attribute != right[i].Attribute
                    || !left[i].Value.Equals(right[i].Value)
                    || left[i].IsInherited != right[i].IsInherited)
                    return false;
            }

            return true;
        }

        private static AttributeWithValue[] Normalize(IEnumerable<AttributeWithValue> source)
        {
            var result = new List<AttributeWithValue>();
            var indexes = new Dictionary<AttributeSO, int>();

            foreach (var stat in source)
            {
                if (stat.Attribute == null)
                {
                    if (!stat.IsInherited)
                        result.Add(stat);
                    continue;
                }

                if (!indexes.TryGetValue(stat.Attribute, out var index))
                {
                    indexes.Add(stat.Attribute, result.Count);
                    result.Add(stat);
                }
                else
                {
                    var duplicate = stat;
                    duplicate.Attribute = null;
                    duplicate.SetInherited(false);
                    result.Add(duplicate);
                }
            }

            return result.ToArray();
        }
#endif
    }

    [Serializable]
    public struct AttributeWithValue
    {
        public AttributeWithValue(AttributeSO attribute, float value)
        {
            Attribute = attribute;
            Value = value;
#if UNITY_EDITOR
            isInherited = false;
#endif
        }

#if UNITY_EDITOR
        [ShowEditorOnlyMetadata]
#endif
        public AttributeSO Attribute;
        public float Value;

#if UNITY_EDITOR
        [SerializeField, HideInInspector] private bool isInherited;

        internal bool IsInherited => isInherited;

        internal void SetInherited()
        {
            isInherited = true;
        }

        internal void SetInherited(bool value)
        {
            isInherited = value;
        }
#endif
    }

#if UNITY_EDITOR
    [CustomEditor(typeof(InitializeStatsSO))]
    internal sealed class InitializeStatsSOEditor : UnityEditor.Editor
    {
        private SerializedProperty inheritProperty;
        private SerializedProperty statsProperty;
        private SerializedProperty inheritedViewProperty;
        private SerializedProperty nonInheritedViewProperty;
        private NativeArrayPropertyList inheritedList;
        private NativeArrayPropertyList nonInheritedList;

        private void OnEnable()
        {
            RefreshProperties();
            inheritedList = new NativeArrayPropertyList(inheritedViewProperty, false);
            nonInheritedList = new NativeArrayPropertyList(nonInheritedViewProperty, true);
        }

        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            RefreshProperties();

            if (inheritProperty == null || statsProperty == null
                || inheritedViewProperty == null || nonInheritedViewProperty == null)
            {
                DrawDefaultInspector();
                return;
            }

            var previousParent = inheritProperty.objectReferenceValue as InitializeStatsSO;
            EditorGUILayout.PropertyField(inheritProperty, new GUIContent("Inherit Init Stats"));
            var parent = inheritProperty.objectReferenceValue as InitializeStatsSO;
            if (parent != null && (parent == target || parent.InheritInitStats != null))
            {
                EditorGUILayout.HelpBox(
                    "Inheritance is limited to one level. Select an InitializeStatsSO that does not inherit another asset.",
                    MessageType.Error);
                inheritProperty.objectReferenceValue = null;
            }

            bool inheritChanged = previousParent != inheritProperty.objectReferenceValue;
            var statsAsset = (InitializeStatsSO)target;
            if (inheritChanged)
            {
                serializedObject.ApplyModifiedProperties();
                Undo.RecordObject(statsAsset, "Update Inherited Stats");
                statsAsset.InitializeInherit();
                EditorUtility.SetDirty(statsAsset);
                serializedObject.Update();
                RefreshProperties();
            }

            parent = ((InitializeStatsSO)target).InheritInitStats;
            if (parent != null)
            {
                if (GUILayout.Button("Initialize Inherit"))
                {
                    Rect buttonRect = GUILayoutUtility.GetLastRect();
                    PopupWindow.Show(buttonRect, new InitializeInheritResetPopup((InitializeStatsSO)target));
                    GUIUtility.ExitGUI();
                }
            }

            if (parent == null)
            {
                DrawUninheritedStats(statsAsset);
                return;
            }

            SyncEditorListsFromStats();
            RefreshProperties();
            inheritedList.SetProperty(inheritedViewProperty);
            nonInheritedList.SetProperty(nonInheritedViewProperty);

            int previousInheritedCount = inheritedViewProperty.arraySize;
            int previousNonInheritedCount = nonInheritedViewProperty.arraySize;
            var previousAttributes = GetViewAttributes();
            inheritedList.Draw(new GUIContent("InheritStats"));
            nonInheritedList.Draw(new GUIContent("Non-Inherited Stats"));

            if (!serializedObject.ApplyModifiedProperties())
                return;

            ClearNewElements(inheritedViewProperty, previousInheritedCount);
            ClearNewElements(nonInheritedViewProperty, previousNonInheritedCount);
            serializedObject.ApplyModifiedProperties();

            WriteStatsFromEditorLists(previousAttributes, parent);
            serializedObject.ApplyModifiedProperties();

            if (statsAsset.NormalizeStats())
                EditorUtility.SetDirty(statsAsset);

            serializedObject.Update();
            RefreshProperties();
            SyncEditorListsFromStats();
        }

        private void DrawUninheritedStats(InitializeStatsSO statsAsset)
        {
            int previousCount = statsProperty.arraySize;
            EditorGUILayout.PropertyField(statsProperty, new GUIContent("Stats"), true);
            if (!serializedObject.ApplyModifiedProperties())
                return;

            ClearNewElements(statsProperty, previousCount);
            serializedObject.ApplyModifiedProperties();
            if (statsAsset.NormalizeStats())
                EditorUtility.SetDirty(statsAsset);

            serializedObject.Update();
            RefreshProperties();
            SyncEditorListsFromStats();
        }

        private void RefreshProperties()
        {
            inheritProperty = serializedObject.FindProperty("inheritInitStats");
            statsProperty = serializedObject.FindProperty("<Stats>k__BackingField");
            inheritedViewProperty = serializedObject.FindProperty("inheritStatsEditorView");
            nonInheritedViewProperty = serializedObject.FindProperty("nonInheritedStatsEditorView");
        }

        private HashSet<AttributeSO> GetViewAttributes()
        {
            var result = new HashSet<AttributeSO>();
            AddAttributes(inheritedViewProperty, result);
            AddAttributes(nonInheritedViewProperty, result);
            return result;
        }

        private static void AddAttributes(SerializedProperty array, HashSet<AttributeSO> result)
        {
            for (int i = 0; i < array.arraySize; i++)
            {
                var attribute = array.GetArrayElementAtIndex(i)
                    .FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue as AttributeSO;
                if (attribute != null)
                    result.Add(attribute);
            }
        }

        private static void ClearNewElements(SerializedProperty array, int previousSize)
        {
            for (int i = previousSize; i < array.arraySize; i++)
            {
                var element = array.GetArrayElementAtIndex(i);
                element.FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue = null;
                element.FindPropertyRelative(nameof(AttributeWithValue.Value)).floatValue = 0f;
                element.FindPropertyRelative("isInherited").boolValue = false;
            }
        }

        private void WriteStatsFromEditorLists(HashSet<AttributeSO> previousAttributes, InitializeStatsSO parent)
        {
            var parentValues = new Dictionary<AttributeSO, float>();
            var currentStats = ((InitializeStatsSO)target).Stats ?? Array.Empty<AttributeWithValue>();
            var inheritedSlots = new List<int>();
            var nonInheritedSlots = new List<int>();
            for (int i = 0; i < currentStats.Length; i++)
            {
                (currentStats[i].IsInherited ? inheritedSlots : nonInheritedSlots).Add(i);
            }

            foreach (var stat in parent != null ? parent.Stats ?? Array.Empty<AttributeWithValue>() : Array.Empty<AttributeWithValue>())
            {
                if (stat.Attribute != null && !parentValues.ContainsKey(stat.Attribute))
                    parentValues.Add(stat.Attribute, stat.Value);
            }

            var updatedStats = new List<OrderedStat>();
            int sequence = 0;
            AddViewStats(inheritedViewProperty, parentValues, previousAttributes, inheritedSlots, updatedStats, ref sequence);
            AddViewStats(nonInheritedViewProperty, parentValues, previousAttributes, nonInheritedSlots, updatedStats, ref sequence);
            updatedStats.Sort((a, b) =>
            {
                int orderComparison = a.Order.CompareTo(b.Order);
                return orderComparison != 0 ? orderComparison : a.Sequence.CompareTo(b.Sequence);
            });

            statsProperty.arraySize = updatedStats.Count;
            for (int i = 0; i < updatedStats.Count; i++)
            {
                var destination = statsProperty.GetArrayElementAtIndex(i);
                destination.FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue = updatedStats[i].Attribute;
                destination.FindPropertyRelative(nameof(AttributeWithValue.Value)).floatValue = updatedStats[i].Value;
                destination.FindPropertyRelative("isInherited").boolValue = updatedStats[i].IsInherited;
            }
        }

        private static void AddViewStats(
            SerializedProperty source,
            Dictionary<AttributeSO, float> parentValues,
            HashSet<AttributeSO> previousAttributes,
            List<int> previousSlots,
            List<OrderedStat> result,
            ref int sequence)
        {
            for (int i = 0; i < source.arraySize; i++)
            {
                var sourceElement = source.GetArrayElementAtIndex(i);
                var attribute = sourceElement.FindPropertyRelative(nameof(AttributeWithValue.Attribute))
                    .objectReferenceValue as AttributeSO;
                float value = sourceElement.FindPropertyRelative(nameof(AttributeWithValue.Value)).floatValue;
                float parentValue = 0f;
                bool inherited = attribute != null && parentValues.TryGetValue(attribute, out parentValue);
                if (inherited && !previousAttributes.Contains(attribute))
                    value = parentValue;

                int order = i < previousSlots.Count
                    ? previousSlots[i]
                    : int.MaxValue;
                result.Add(new OrderedStat(attribute, value, inherited, order, sequence++));
            }
        }

        private readonly struct OrderedStat
        {
            public readonly AttributeSO Attribute;
            public readonly float Value;
            public readonly bool IsInherited;
            public readonly int Order;
            public readonly int Sequence;

            public OrderedStat(AttributeSO attribute, float value, bool isInherited, int order, int sequence)
            {
                Attribute = attribute;
                Value = value;
                IsInherited = isInherited;
                Order = order;
                Sequence = sequence;
            }
        }

        private void SyncEditorListsFromStats()
        {
            var inherited = new List<AttributeWithValue>();
            var nonInherited = new List<AttributeWithValue>();
            foreach (var stat in ((InitializeStatsSO)target).Stats ?? Array.Empty<AttributeWithValue>())
            {
                if (stat.IsInherited)
                    inherited.Add(stat);
                else
                    nonInherited.Add(stat);
            }

            bool changed = !ViewMatches(inheritedViewProperty, inherited, true)
                || !ViewMatches(nonInheritedViewProperty, nonInherited, false);
            if (!changed)
                return;

            WriteView(inheritedViewProperty, inherited, true);
            WriteView(nonInheritedViewProperty, nonInherited, false);
            serializedObject.ApplyModifiedProperties();
            serializedObject.Update();
            RefreshProperties();
        }

        private static bool ViewMatches(SerializedProperty view, List<AttributeWithValue> stats, bool inherited)
        {
            if (view.arraySize != stats.Count)
                return false;
            for (int i = 0; i < stats.Count; i++)
            {
                var element = view.GetArrayElementAtIndex(i);
                if (element.FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue != stats[i].Attribute
                    || !element.FindPropertyRelative(nameof(AttributeWithValue.Value)).floatValue.Equals(stats[i].Value)
                    || element.FindPropertyRelative("isInherited").boolValue != inherited)
                    return false;
            }
            return true;
        }

        private static void WriteView(SerializedProperty view, List<AttributeWithValue> stats, bool inherited)
        {
            view.arraySize = stats.Count;
            for (int i = 0; i < stats.Count; i++)
            {
                var element = view.GetArrayElementAtIndex(i);
                element.FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue = stats[i].Attribute;
                element.FindPropertyRelative(nameof(AttributeWithValue.Value)).floatValue = stats[i].Value;
                element.FindPropertyRelative("isInherited").boolValue = inherited;
            }
        }

        private sealed class NativeArrayPropertyList
        {
            // Use the same wrapper Unity's default Inspector uses for array fields.
            private static readonly Type WrapperType = typeof(UnityEditor.Editor).Assembly.GetType(
                "UnityEditorInternal.ReorderableListWrapper");
            private static readonly ConstructorInfo WrapperConstructor = WrapperType?.GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(SerializedProperty), typeof(GUIContent), typeof(bool) }, null);
            private static readonly PropertyInfo WrapperProperty = WrapperType?.GetProperty(
                "Property", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            private static readonly MethodInfo GetHeightMethod = WrapperType?.GetMethod(
                "GetHeight", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            private static readonly MethodInfo DrawMethod = WrapperType?.GetMethod(
                "Draw", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, new[] { typeof(GUIContent), typeof(Rect), typeof(Rect), typeof(string), typeof(bool) }, null);
            private static readonly FieldInfo ReorderableListField = WrapperType?.GetField(
                "m_ReorderableList", BindingFlags.Instance | BindingFlags.NonPublic);
            private readonly object wrapper;
            private readonly bool allowAdd;

            public NativeArrayPropertyList(SerializedProperty property, bool allowAdd)
            {
                if (WrapperConstructor == null || ReorderableListField == null || DrawMethod == null
                    || GetHeightMethod == null || WrapperProperty == null)
                    throw new MissingMemberException("Unity's native Inspector array list API was not found.");

                this.allowAdd = allowAdd;
                wrapper = WrapperConstructor.Invoke(new object[] { property, GUIContent.none, true });
                SetProperty(property);
            }

            public void SetProperty(SerializedProperty property)
            {
                WrapperProperty.SetValue(wrapper, property);
                var list = ReorderableListField.GetValue(wrapper);
                var displayAdd = list.GetType().GetField("displayAdd");
                if (displayAdd == null)
                    throw new MissingMemberException("Unity's native Inspector list add control was not found.");
                displayAdd.SetValue(list, allowAdd);
            }

            public void Draw(GUIContent label)
            {
                float height = (float)GetHeightMethod.Invoke(wrapper, null);
                Rect rect = EditorGUILayout.GetControlRect(false, height, GUILayout.ExpandWidth(true));
                DrawMethod.Invoke(wrapper, new object[] { label, rect, rect, null, true });
            }
        }
    }

    internal sealed class InitializeInheritResetPopup : PopupWindowContent
    {
        private struct ResetItem
        {
            public AttributeSO Attribute;
            public float CurrentValue;
            public float ParentValue;
            public bool IsMissing;
        }

        private InitializeStatsSO statsAsset;
        private ResetItem[] items;
        private bool[] selected;
        private Vector2 scrollPosition;

        public InitializeInheritResetPopup(InitializeStatsSO asset)
        {
            Initialize(asset);
        }

        public override Vector2 GetWindowSize() =>
            new Vector2(420f, Mathf.Clamp(90f + Mathf.Min(items?.Length ?? 0, 12) * 20f, 150f, 360f));

        private void Initialize(InitializeStatsSO asset)
        {
            statsAsset = asset;
            var parentValues = new Dictionary<AttributeSO, float>();
            foreach (var stat in asset.InheritInitStats.Stats ?? Array.Empty<AttributeWithValue>())
            {
                if (stat.Attribute != null && !parentValues.ContainsKey(stat.Attribute))
                    parentValues.Add(stat.Attribute, stat.Value);
            }

            var resetItems = new List<ResetItem>();
            var existingAttributes = new HashSet<AttributeSO>();
            var inheritedValues = new Dictionary<AttributeSO, float>();
            foreach (var stat in asset.Stats ?? Array.Empty<AttributeWithValue>())
            {
                if (stat.Attribute == null)
                    continue;

                existingAttributes.Add(stat.Attribute);
                if (stat.IsInherited && !inheritedValues.ContainsKey(stat.Attribute))
                    inheritedValues.Add(stat.Attribute, stat.Value);
            }

            foreach (var parentValue in parentValues)
            {
                if (inheritedValues.TryGetValue(parentValue.Key, out float currentValue))
                {
                    resetItems.Add(new ResetItem
                    {
                        Attribute = parentValue.Key,
                        CurrentValue = currentValue,
                        ParentValue = parentValue.Value
                    });
                }
                else if (!existingAttributes.Contains(parentValue.Key))
                {
                    resetItems.Add(new ResetItem
                    {
                        Attribute = parentValue.Key,
                        ParentValue = parentValue.Value,
                        IsMissing = true
                    });
                }
            }

            items = resetItems.ToArray();
            selected = new bool[items.Length];
        }

        public override void OnGUI(Rect rect)
        {
            EditorGUILayout.LabelField("选择要恢复或重置的继承属性：", EditorStyles.wordWrappedLabel);
            EditorGUILayout.Space(4f);

            if (items == null || items.Length == 0)
            {
                EditorGUILayout.HelpBox("没有可恢复或重置的继承属性。", MessageType.Info);
            }
            else
            {
                EditorGUILayout.BeginHorizontal();
                GUILayout.Space(18f);
                GUILayout.Label("属性", EditorStyles.boldLabel, GUILayout.Width(150f));
                GUILayout.Label("当前数值", EditorStyles.boldLabel, GUILayout.Width(85f));
                GUILayout.Label("父模板数值", EditorStyles.boldLabel, GUILayout.Width(95f));
                EditorGUILayout.EndHorizontal();

                float listHeight = Mathf.Min(items.Length * 20f, 240f);
                scrollPosition = EditorGUILayout.BeginScrollView(scrollPosition, GUILayout.Height(listHeight));
                for (int i = 0; i < items.Length; i++)
                {
                    ResetItem item = items[i];
                    EditorGUILayout.BeginHorizontal();
                    selected[i] = GUILayout.Toggle(selected[i], GUIContent.none, GUILayout.Width(18f));
                    GUILayout.Label(item.Attribute.name, GUILayout.Width(150f));
                    GUILayout.Label(item.IsMissing ? "缺失" : item.CurrentValue.ToString("G9"), GUILayout.Width(85f));
                    GUILayout.Label(item.ParentValue.ToString("G9"), GUILayout.Width(95f));
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }

            EditorGUILayout.BeginHorizontal();
            bool allSelected = items.Length > 0;
            for (int i = 0; i < selected.Length && allSelected; i++)
                allSelected &= selected[i];

            EditorGUI.BeginDisabledGroup(items.Length == 0);
            bool selectAll = EditorGUILayout.ToggleLeft("全选", allSelected, GUILayout.Width(100f));
            EditorGUI.EndDisabledGroup();
            if (selectAll != allSelected)
                Array.Fill(selected, selectAll);

            GUILayout.FlexibleSpace();
            if (GUILayout.Button("确认", GUILayout.Width(80f)))
                Confirm();
            if (GUILayout.Button("取消", GUILayout.Width(80f)))
                editorWindow.Close();
            EditorGUILayout.EndHorizontal();
        }

        private void Confirm()
        {
            var selectedAttributes = new HashSet<AttributeSO>();
            for (int i = 0; i < items.Length; i++)
            {
                if (selected[i])
                    selectedAttributes.Add(items[i].Attribute);
            }

            if (statsAsset != null && selectedAttributes.Count > 0)
            {
                Undo.RecordObject(statsAsset, "Restore Inherited Attribute Values");
                statsAsset.ResetInheritedValues(selectedAttributes);
                statsAsset.RestoreMissingInheritedStats(selectedAttributes);
                EditorUtility.SetDirty(statsAsset);
            }

            editorWindow.Close();
        }
    }

#endif
}
