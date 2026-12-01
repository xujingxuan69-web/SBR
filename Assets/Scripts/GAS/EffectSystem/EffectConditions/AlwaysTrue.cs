using System;

namespace SBR.GAS.EffectSystem.EffectConditions
{
    [Serializable]
    public class AlwaysTrue : IEffectCondition
    {
        public bool IsPass(GameplayEffectSpec effectSpec) => true;
    }
}