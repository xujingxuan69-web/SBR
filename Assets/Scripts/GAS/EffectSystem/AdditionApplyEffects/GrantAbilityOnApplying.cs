using System;
using SBR.GAS.AbilitySystem.ScriptableObjects;
using SBR.GAS.Components;
using UnityEngine;


namespace SBR.GAS.EffectSystem.AdditionApplyEffects
{
    [Serializable]
    public class GrantAbilityOnApplying : IAdditionApplyEffect
    {
        /// <summary>
        /// Grant these abilities to the Target when this GameplayEffect is successfully applied.
        /// will be removed from the Target when effect is removed.
        /// </summary>
        [field: SerializeField]
        public AbilitySO[] Abilities { get; private set; } = Array.Empty<AbilitySO>();

        public void OnEffectSpecApplied(AbilitySystemComponent target)
        {
            foreach (var ability in Abilities)
            {
                target.AbilitySystem.GiveAbility(ability);
            }
        }

        public void OnEffectSpecRemoved(AbilitySystemComponent target)
        {
            foreach (var ability in Abilities)
            {
                target.AbilitySystem.RemoveAbility(ability);
            }
        }
    }
}