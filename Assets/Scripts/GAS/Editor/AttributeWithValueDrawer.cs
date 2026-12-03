using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;

namespace SBR.GAS.AttributeSystem.ScriptableObjects
{
    [CustomPropertyDrawer(typeof(AttributeWithValue))]
    internal sealed class AttributeWithValueDrawer : PropertyDrawer
    {
        private static AttributeSO[] availableAttributes;
        private static readonly Type ObjectSelectorType = typeof(Editor).Assembly.GetType("UnityEditor.ObjectSelector");
        private static readonly PropertyInfo ObjectSelectorInstance = ObjectSelectorType?.GetProperty(
            "get", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
        private static readonly MethodInfo ShowObjectSelectorMethod = ObjectSelectorType?.GetMethod(
            "Show",
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
            null,
            new[]
            {
                typeof(Type), typeof(SerializedProperty), typeof(bool), typeof(List<int>),
                typeof(Action<UnityEngine.Object>), typeof(Action<UnityEngine.Object>)
            },
            null);
        private static readonly FieldInfo SharedObjectSelector = ObjectSelectorType?.GetField(
            "s_SharedObjectSelector", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly FieldInfo ObjectSelectorListArea = ObjectSelectorType?.GetField(
            "m_ListArea", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ObjectSelectorSearchFilter = ObjectSelectorType?.GetField(
            "m_SearchFilter", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ObjectSelectorEditedProperty = ObjectSelectorType?.GetField(
            "m_EditedProperty", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ObjectSelectorModalUndoGroup = ObjectSelectorType?.GetField(
            "m_ModalUndoGroup", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo ShowObjectsInListMethod = typeof(Editor).Assembly.GetType(
                "UnityEditor.ObjectListArea")?.GetMethod(
                "ShowObjectsInList", BindingFlags.Instance | BindingFlags.Public,
                null, new[] { typeof(int[]) }, null);
        private static readonly MethodInfo GetCurrentVisibleNamesMethod = typeof(Editor).Assembly.GetType(
                "UnityEditor.ObjectListArea")?.GetMethod(
                "GetCurrentVisibleNames", BindingFlags.Instance | BindingFlags.Public);

        private static HashSet<int> activeAllowedInstanceIDSet;
        private static string lastObjectSelectorSearchFilter;
        private static string[] lastVisibleObjectNames;

        static AttributeWithValueDrawer()
        {
            EditorApplication.projectChanged += () => availableAttributes = null;
        }

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            if (!property.isExpanded)
                return EditorGUIUtility.singleLineHeight;

            var attribute = property.FindPropertyRelative(nameof(AttributeWithValue.Attribute));
            float attributeHeight = EditorGUIUtility.singleLineHeight
                + global::ShowEditorOnlyMetadataDrawer.GetReferencedMetadataHeight(attribute.objectReferenceValue);
            return EditorGUIUtility.singleLineHeight * 2f
                + EditorGUIUtility.standardVerticalSpacing * 2f
                + attributeHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            EditorGUI.BeginProperty(position, label, property);
            try
            {
                var attribute = property.FindPropertyRelative(nameof(AttributeWithValue.Attribute));
                var value = property.FindPropertyRelative(nameof(AttributeWithValue.Value));
                var inheritedFlag = property.FindPropertyRelative("isInherited");

                var selectedAttribute = attribute.objectReferenceValue as AttributeSO;
                if (selectedAttribute != null && IsUsedBySibling(property, selectedAttribute))
                {
                    attribute.objectReferenceValue = null;
                    if (inheritedFlag != null)
                        inheritedFlag.boolValue = false;
                }

                float lineHeight = EditorGUIUtility.singleLineHeight;
                var headerRect = new Rect(position.x, position.y, position.width, lineHeight);
                string attributeName = attribute.objectReferenceValue != null
                    ? attribute.objectReferenceValue.name
                    : "None";
                property.isExpanded = EditorGUI.Foldout(
                    headerRect, property.isExpanded, new GUIContent(attributeName), true);
                if (!property.isExpanded)
                    return;

                float contentY = position.y + lineHeight + EditorGUIUtility.standardVerticalSpacing;
                var attributeLabel = new GUIContent("Attribute");
                float metadataHeight = global::ShowEditorOnlyMetadataDrawer.GetReferencedMetadataHeight(
                    attribute.objectReferenceValue);
                float attributeHeight = lineHeight + metadataHeight;
                var attributeRect = new Rect(position.x, contentY, position.width, attributeHeight);
                var selectorRect = new Rect(attributeRect.x, attributeRect.y, attributeRect.width, lineHeight);
                var valueRect = new Rect(position.x,
                    contentY + attributeHeight + EditorGUIUtility.standardVerticalSpacing,
                    position.width,
                    EditorGUIUtility.singleLineHeight);

                var fieldRect = EditorGUI.PrefixLabel(selectorRect, attributeLabel);
                DrawAttributeObjectField(fieldRect, property, attribute);

                var metadataRect = new Rect(attributeRect.x,
                    attributeRect.y + lineHeight + EditorGUIUtility.standardVerticalSpacing,
                    attributeRect.width,
                    Mathf.Max(0f, metadataHeight - EditorGUIUtility.standardVerticalSpacing));
                global::ShowEditorOnlyMetadataDrawer.DrawReferencedMetadata(
                    metadataRect, attribute.objectReferenceValue);

                EditorGUI.PropertyField(valueRect, value, new GUIContent("Value"));
            }
            finally
            {
                EditorGUI.EndProperty();
            }
        }

        private static void DrawAttributeObjectField(
            Rect position, SerializedProperty element, SerializedProperty attributeProperty)
        {
            Event currentEvent = Event.current;
            if (position.Contains(currentEvent.mousePosition)
                && currentEvent.type == EventType.MouseDown
                && currentEvent.button == 0
                && IsObjectPickerButton(position, currentEvent.mousePosition))
            {
                DrawObjectFieldWithoutInput(position, attributeProperty);
                currentEvent.Use();
                ShowFilteredObjectPicker(element, attributeProperty);
                GUIUtility.ExitGUI();
            }

            UnityEngine.Object previous = attributeProperty.objectReferenceValue;
            var selected = EditorGUI.ObjectField(
                position, previous, typeof(AttributeSO), false);
            if (selected == previous)
                return;

            var selectedAttribute = selected as AttributeSO;
            attributeProperty.objectReferenceValue = selectedAttribute != null
                && IsUsedBySibling(element, selectedAttribute)
                    ? null
                    : selectedAttribute;
        }

        private static void DrawObjectFieldWithoutInput(Rect position, SerializedProperty attributeProperty)
        {
            Event currentEvent = Event.current;
            EventType eventType = currentEvent.type;
            currentEvent.type = EventType.Ignore;
            EditorGUI.ObjectField(position, attributeProperty.objectReferenceValue, typeof(AttributeSO), false);
            currentEvent.type = eventType;
        }

        private static bool IsObjectPickerButton(Rect position, Vector2 mousePosition)
        {
            float buttonWidth = Mathf.Min(19f, position.width);
            var buttonRect = new Rect(position.xMax - buttonWidth, position.y, buttonWidth, position.height);
            return buttonRect.Contains(mousePosition);
        }

        private static void ShowFilteredObjectPicker(
            SerializedProperty element, SerializedProperty attributeProperty)
        {
            var usedAttributes = new HashSet<AttributeSO>();
            foreach (var statsProperty in GetAttributeLists(element.serializedObject))
            {
                for (int i = 0; i < statsProperty.arraySize; i++)
                {
                    var sibling = statsProperty.GetArrayElementAtIndex(i);
                    if (sibling.propertyPath == element.propertyPath)
                        continue;

                    var siblingAttribute = sibling.FindPropertyRelative(nameof(AttributeWithValue.Attribute))
                        .objectReferenceValue as AttributeSO;
                    if (siblingAttribute != null)
                        usedAttributes.Add(siblingAttribute);
                }
            }

            var allowedInstanceIDs = new List<int>();
            foreach (var candidate in GetAvailableAttributes())
            {
                if (!usedAttributes.Contains(candidate))
                    allowedInstanceIDs.Add(candidate.GetInstanceID());
            }

            if (ObjectSelectorInstance == null || ShowObjectSelectorMethod == null
                || SharedObjectSelector == null || ObjectSelectorListArea == null
                || ObjectSelectorSearchFilter == null || ObjectSelectorEditedProperty == null
                || ObjectSelectorModalUndoGroup == null || ShowObjectsInListMethod == null
                || GetCurrentVisibleNamesMethod == null)
            {
                Debug.LogError("This Unity version does not expose the filtered Object Picker API.",
                    element.serializedObject.targetObject);
                return;
            }

            // Open Unity's picker, then provide the filtered IDs to its native asset list.
            object selector = ObjectSelectorInstance.GetValue(null);
            ShowObjectSelectorMethod.Invoke(selector, new object[]
            {
                typeof(AttributeSO), attributeProperty, false, allowedInstanceIDs, null,
                new Action<UnityEngine.Object>(selected => ApplyPickerSelection(element, attributeProperty, selected))
            });

            activeAllowedInstanceIDSet = new HashSet<int>(allowedInstanceIDs);
            lastObjectSelectorSearchFilter = null;
            lastVisibleObjectNames = null;
            EditorApplication.update -= RefreshObjectSelectorList;
            EditorApplication.update += RefreshObjectSelectorList;
            RefreshObjectSelectorList();
        }

        private static void ApplyPickerSelection(
            SerializedProperty element, SerializedProperty attributeProperty, UnityEngine.Object selected)
        {
            var selectedAttribute = selected as AttributeSO;
            if (selectedAttribute != null && IsUsedBySibling(element, selectedAttribute))
                return;

            attributeProperty.objectReferenceValue = selectedAttribute;
            attributeProperty.serializedObject.ApplyModifiedProperties();
        }

        private static void RefreshObjectSelectorList()
        {
            var selector = SharedObjectSelector?.GetValue(null);
            if (selector == null
                || ObjectSelectorEditedProperty?.GetValue(selector) == null
                || (int)ObjectSelectorModalUndoGroup.GetValue(selector) < 0)
            {
                EditorApplication.update -= RefreshObjectSelectorList;
                activeAllowedInstanceIDSet = null;
                lastVisibleObjectNames = null;
                return;
            }

            string searchFilter = ObjectSelectorSearchFilter.GetValue(selector) as string ?? string.Empty;
            var listArea = ObjectSelectorListArea.GetValue(selector);
            if (listArea == null)
                return;

            if (activeAllowedInstanceIDSet == null)
                return;

            var currentNames = (string[])GetCurrentVisibleNamesMethod.Invoke(listArea, null);
            if (searchFilter == lastObjectSelectorSearchFilter
                && AreEqual(currentNames, lastVisibleObjectNames))
                return;

            lastObjectSelectorSearchFilter = searchFilter;

            var candidates = new List<AttributeSO>();
            if (string.IsNullOrWhiteSpace(searchFilter))
            {
                candidates.AddRange(GetAvailableAttributes());
            }
            else
            {
                foreach (string guid in AssetDatabase.FindAssets($"{searchFilter} t:AttributeSO"))
                {
                    string path = AssetDatabase.GUIDToAssetPath(guid);
                    var attribute = AssetDatabase.LoadAssetAtPath<AttributeSO>(path);
                    if (attribute != null)
                        candidates.Add(attribute);
                }
            }
            candidates.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));

            var visibleIDs = new List<int>(candidates.Count);
            foreach (var attribute in candidates)
            {
                int instanceID = attribute.GetInstanceID();
                if (activeAllowedInstanceIDSet.Contains(instanceID))
                    visibleIDs.Add(instanceID);
            }

            ShowObjectsInListMethod.Invoke(listArea, new object[] { visibleIDs.ToArray() });
            lastVisibleObjectNames = (string[])GetCurrentVisibleNamesMethod.Invoke(listArea, null);
        }

        private static bool AreEqual(string[] first, string[] second)
        {
            if (ReferenceEquals(first, second))
                return true;
            if (first == null || second == null || first.Length != second.Length)
                return false;

            for (int i = 0; i < first.Length; i++)
            {
                if (first[i] != second[i])
                    return false;
            }

            return true;
        }

        private static AttributeSO[] GetAvailableAttributes()
        {
            if (availableAttributes != null)
                return availableAttributes;

            var attributes = new List<AttributeSO>();
            foreach (string guid in AssetDatabase.FindAssets("t:AttributeSO"))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                var attribute = AssetDatabase.LoadAssetAtPath<AttributeSO>(path);
                if (attribute != null)
                    attributes.Add(attribute);
            }

            attributes.Sort((a, b) => string.Compare(a.name, b.name, StringComparison.OrdinalIgnoreCase));
            availableAttributes = attributes.ToArray();
            return availableAttributes;
        }

        private static bool IsUsedBySibling(SerializedProperty element, AttributeSO attribute)
        {
            foreach (var statsProperty in GetAttributeLists(element.serializedObject))
            {
                for (int i = 0; i < statsProperty.arraySize; i++)
                {
                    var sibling = statsProperty.GetArrayElementAtIndex(i);
                    if (sibling.propertyPath != element.propertyPath
                        && sibling.FindPropertyRelative(nameof(AttributeWithValue.Attribute)).objectReferenceValue == attribute)
                        return true;
                }
            }

            return false;
        }

        private static IEnumerable<SerializedProperty> GetAttributeLists(SerializedObject serializedObject)
        {
            var parent = serializedObject.FindProperty("inheritInitStats");
            if (parent == null || parent.objectReferenceValue == null)
            {
                var stats = serializedObject.FindProperty("<Stats>k__BackingField");
                if (stats != null)
                    yield return stats;
                yield break;
            }

            var inherited = serializedObject.FindProperty("inheritStatsEditorView");
            var nonInherited = serializedObject.FindProperty("nonInheritedStatsEditorView");
            if (inherited != null && nonInherited != null)
            {
                yield return inherited;
                yield return nonInherited;
                yield break;
            }

            var fallbackStats = serializedObject.FindProperty("<Stats>k__BackingField");
            if (fallbackStats != null)
                yield return fallbackStats;
        }

    }
}
