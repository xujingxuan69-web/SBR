using UnityEngine;

namespace SBR.GAS.AttributeSystem.Components
{
    public class StatsInitializer : MonoBehaviour
    {
        [SerializeField] private AttributeSystemBehaviour _attributeSystem;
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

        public void InitStats()
        {   //为AttributeSystemBehaviour提供初始化的中转与执行

            foreach (var stat in _statsProvider.Stats)
            {
                _attributeSystem.AddAttribute(stat.Attribute);
                _attributeSystem.SetAttributeBaseValue(stat.Attribute, stat.Value);
            }

            _attributeSystem.UpdateAttributeValues();
        }
    }
}
