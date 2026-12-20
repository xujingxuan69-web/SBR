using UnityEngine;

namespace SBR.GAS.AttributeSystem.Components
{
    public class StatsInitializer : MonoBehaviour
    {
        [SerializeField] private AttributeSystemBehaviour _attributeSystem;
        public AttributeSystemBehaviour AttributeSystem => _attributeSystem;
        [SerializeField] private bool _initOnStart = false;
        [SerializeReference, SubclassSelector] private IStatsProvider _statsProvider;

        private void OnValidate()
        {
            if (_attributeSystem != null) return;
            _attributeSystem = GetComponent<AttributeSystemBehaviour>();
        }

        private void Start()
        {
            if (_initOnStart) InitStats();
        }

        public float GetInitialValue(SBR.GAS.AttributeSystem.ScriptableObjects.AttributeSO attribute)
        {
            if (attribute && _statsProvider?.Stats != null)
                foreach (var stat in _statsProvider.Stats)
                    if (stat.Attribute == attribute) return stat.Value;
            return 0f;
        }

        public void InitStats()
        {
            if (_attributeSystem == null || _statsProvider == null || _statsProvider.Stats == null)
            {
                Debug.LogError("StatsInitializer requires an AttributeSystemBehaviour and a valid StatsProvider.", this);
                return;
            }

            _attributeSystem.ResetGeneratedAttributeBindings();
            foreach (var stat in _statsProvider.Stats)
            {
                if (stat.Attribute == null)
                {
                    Debug.LogError("StatsProvider contains an entry with no AttributeSO.", this);
                    continue;
                }

                _attributeSystem.BindGeneratedAttribute(stat.Attribute);
                _attributeSystem.AddAttribute(stat.Attribute);
                _attributeSystem.SetAttributeBaseValue(stat.Attribute, stat.Value);
            }

            _attributeSystem.UpdateAttributeValues();
        }
    }
}
