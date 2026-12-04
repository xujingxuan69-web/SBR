using System;
using UnityEngine;
using SBR.GAS.AttributeSystem.ScriptableObjects;

namespace SBR.GAS.AttributeSystem.Components
{
    public interface IStatsProvider
    {
        AttributeWithValue[] Stats { get; }
    }


    //当前两个类作用相同，区别在于数据来源不同
    //InlineStatsProvider-直接填写属性配置，适合少量属性
    //ScriptableObjectStatsProvider-通过数组获取SO属性，适合复杂、可复用的属性
    //通过这种方式，使用者可以统一通过IStatsProvider.Stats获取属性
    [Serializable]
    public class InlineStatsProvider : IStatsProvider
    { 
        [field: SerializeField]
        public AttributeWithValue[] Stats { get; private set; }
    }


    [Serializable]
    public class ScriptableObjectStatsProvider : IStatsProvider
    {
        [SerializeField]
        private InitializeStatsSO _initializeStats;
        public AttributeWithValue[] Stats => _initializeStats != null ? _initializeStats.Stats : null;
    }
}
