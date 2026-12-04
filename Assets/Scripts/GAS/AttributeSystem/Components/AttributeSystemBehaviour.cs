using UnityEngine;
using System.Collections.Generic;
using SBR.GAS.AttributeSystem.ScriptableObjects;

namespace SBR.GAS.AttributeSystem.Components
{
    [DisallowMultipleComponent]
    public partial class AttributeSystemBehaviour : MonoBehaviour
    {
        public delegate void PreAttributeChangeDelegate(AttributeSO attribute, AttributeValue newValue);
        //delegate-声明固定回调方法格式(参数、返回类型)的委托，该委托只能订阅该固定格式的方法
        public delegate void PostAttributeChangeDelegate(AttributeSO attribute,
            AttributeValue oldValue, AttributeValue newValue);

        public event PreAttributeChangeDelegate PreAttributeChange;
        //事件的订阅方法的格式要与声明委托的订阅方法的格式相同
        //实际上这里的声明与直接用using System + Action/System.Action<...>等价
        public event PostAttributeChangeDelegate PostAttributeChange;
        //此处是其它脚本的属性变化前后事件的订阅入口

        [SerializeField] private bool _initOnAwake = true;

        [SerializeField, Tooltip("在此处添加属性变化前后调用的默认事件")]
        private List<AttributesEventBase> _attributeEvents = new();

        [SerializeField, Tooltip("此处是StatsProvider提供的默认属性")]
        private List<AttributeSO> _attributes = new();
        public List<AttributeSO> Attributes => _attributes;

        [SerializeField] private List<AttributeValue> _attributeValues = new();

        public List<AttributeValue> AttributeValues => _attributeValues;


        private readonly Dictionary<AttributeSO, int> _attributeIndexCache = new();

        internal void BindGeneratedAttribute(AttributeSO attribute) => BindGeneratedAttributeAccessor(attribute);
        internal void ResetGeneratedAttributeBindings() => ClearGeneratedAttributeAccessors();
        partial void BindGeneratedAttributeAccessor(AttributeSO attribute);
        partial void ClearGeneratedAttributeAccessors();

        private bool _isCacheDirty = true;  //表示索引是否可能过期

        private void Awake()
        {
            if (_initOnAwake) Init();
        }

        public virtual void Init()
        {
            MarkCacheDirty();
            InitializeAttributeValues();
            GetAttributeIndexCache();
        }

        private void InitializeAttributeValues()    //对于默认属性_attributes进行初始化
        {
            _attributeValues = new List<AttributeValue>();
            
            var attributes = new List<AttributeSO>(_attributes);
            _attributes = new();    //new() 和 new <类型>() 的作用是相同的
            //暂存与清空_attributes是为了复用AddAttribute的添加和去重逻辑
            
            for (var index = 0; index < attributes.Count; index++)
            {
                var attribute = attributes[index];
                AddAttribute(attribute);
            }
        }

        private void MarkCacheDirty()
        {
            _isCacheDirty = true;
        }

        public Dictionary<AttributeSO, int> GetAttributeIndexCache()
        {   //在索引可能过期的情况下，重建索引
            //同时可以通过GetAttributeIndexCache.ContainsKey(AttributeSO)校验是否存在属性
            if (!_isCacheDirty) return _attributeIndexCache;

            _attributeIndexCache.Clear();
            for (int i = 0; i < _attributeValues.Count; i++)
            {
                _attributeIndexCache.Add(_attributeValues[i].Attribute, i);
            }

            _isCacheDirty = false;

            return _attributeIndexCache;
        }

        public bool TryAddModifierToAttribute(Modifier modifier, AttributeSO attributeToModify,
            EModifierType modifierType = EModifierType.External)
        {   //当存在对应属性的前提下，向对应属性添加修饰器
            var cache = GetAttributeIndexCache();

            if (!cache.TryGetValue(attributeToModify, out var index)) return false;

            var attributeValue = _attributeValues[index];
            switch (modifierType)
            {
                case EModifierType.Core:
                    attributeValue.CoreModifier += modifier;
                    break;
                case EModifierType.External:
                    attributeValue.ExternalModifier += modifier;
                    break;
            }

            var attributeWithNewModifier = attributeValue.CalculateCurrentValue(this);
            SetAttributeValue(attributeToModify, attributeWithNewModifier);

            return true;
        }

        public bool HasAttribute(AttributeSO attributeSO, out AttributeValue value)
        {
            var cache = GetAttributeIndexCache();
            if (cache.TryGetValue(attributeSO, out var index))
            {
                value = _attributeValues[index];
                return true;
            }

            value = new AttributeValue();
            return false;
        }

        public void AddAttribute(AttributeSO attribute)
        {
            var cache = GetAttributeIndexCache();   //获取当前属性索引
            if (cache.ContainsKey(attribute))   //属性去重
                return;

            MarkCacheDirty();
            _attributes.Add(attribute);
            var attributeValue = new AttributeValue(attribute);
            _attributeValues.Add(attributeValue.CalculateInitialValue(this));
        }

        public void UpdateAttributeValues()
        {
            for (int i = 0; i < _attributeValues.Count; i++)
            {
                AttributeValue oldAttributeValue = _attributeValues[i];
                var evaluatedAttribute = oldAttributeValue.CalculateCurrentValue(this);

                UpdateAttributeValueIfNotEquals(evaluatedAttribute, oldAttributeValue);
            }
        }

        private void UpdateAttributeValueIfNotEquals(AttributeValue newValue, AttributeValue oldValue)
        {   //在目标值不近似初始值的情况下更新属性值
            if (Mathf.Approximately(newValue.CurrentValue, oldValue.CurrentValue)) return;

            SetAttributeValue(oldValue.Attribute, newValue);
        }


        public bool TryGetAttributeValue(AttributeSO attribute, out AttributeValue value)
        {
            var cache = GetAttributeIndexCache();
            if (cache.TryGetValue(attribute, out var index))
            {
                value = _attributeValues[index].Clone();
                return true;
            }

            value = new AttributeValue();
            Debug.LogWarning($"AttributeSystemBehaviour" +
                $"::TryGetAttributeValue::Attribute {attribute.name} not found in the system");
            return false;
        }


        public void SetAttributeBaseValue(AttributeSO attribute, float value)
        {   //设置属性的基础值
            if (attribute == null)
            {
                Debug.LogWarning($"AttributeSystemBehaviour::SetAttributeBaseValue::Attribute is null");
                return;
            }

            var cache = GetAttributeIndexCache();
            if (!cache.TryGetValue(attribute, out var index))
            {
                AddAttribute(attribute);
                index = _attributeValues.Count - 1;
            }

            var attributeValue = _attributeValues[index];
            attributeValue.BaseValue = value;
            var evaluatedAttribute = attributeValue.CalculateCurrentValue(this);
            SetAttributeValue(attribute, evaluatedAttribute);

            UpdateAttributeValues(); //某个属性的变化可能导致其它属性的变化
        }


        public void SetAttributeValue(AttributeSO attribute, AttributeValue attributeValue)
        {   //设置属性值，并触发属性值更改前后的事件
            var cache = GetAttributeIndexCache();
            if (!cache.TryGetValue(attribute, out var index)) return;

            foreach (var preAttributeChangeChannel in _attributeEvents)
            {
                if (preAttributeChangeChannel) preAttributeChangeChannel.PreAttributeChange(this, ref attributeValue);
            }

            var oldValue = _attributeValues[index];
            PreAttributeChange?.Invoke(oldValue.Attribute, attributeValue); 
            _attributeValues[index] = attributeValue;
            PostAttributeChange?.Invoke(attributeValue.Attribute, oldValue, attributeValue);
            
            foreach (var preAttributeChangeChannel in _attributeEvents)
            {
                if (preAttributeChangeChannel) preAttributeChangeChannel.PostAttributeChange(this, ref oldValue, ref attributeValue);
            }
        }


        public void ResetAllAttributes()
        {   //重置属性值，包括基础值、当前值、核心修饰器、外部修饰器
            for (int i = 0; i < _attributeValues.Count; i++)
            {
                var defaultAttributeValue = new AttributeValue(_attributeValues[i].Attribute);
                _attributeValues[i] = defaultAttributeValue;
            }
        }


        public void ResetAttributeModifiers()
        {   //重置属性的核心修饰器和外部修饰器
            for (int i = 0; i < _attributeValues.Count; i++)
            {
                var attributeValue = _attributeValues[i];
                attributeValue.ExternalModifier = attributeValue.CoreModifier = new Modifier();
                _attributeValues[i] = attributeValue;
            }
        }
    }
}
