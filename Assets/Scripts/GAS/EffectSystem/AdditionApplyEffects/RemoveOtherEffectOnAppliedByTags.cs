using System;
using SBR.GAS.Components;
using SBR.GAS.TagSystem.ScriptableObjects;
using UnityEngine;

namespace SBR.GAS.EffectSystem.AdditionApplyEffects
{
    [Serializable]
    public class RemoveOtherEffectOnAppliedByTags : IAdditionApplyEffect
    {
        /// <summary>
        /// GameplayEffects on the Target that have any of these tags in their Asset Tags or Granted Tags
        /// will be removed from the Target when this GameplayEffect is successfully applied.
        /// </summary>
        [field: SerializeField]
        public TagSO[] Tags { get; private set; } = Array.Empty<TagSO>();

        public void OnEffectSpecApplied(AbilitySystemComponent target)
        {
            foreach (var tag in Tags)
            {
                target.GameplayEffectSystem.ExpireEffectWithTagImmediately(tag);
            }
        }

        public void OnEffectSpecRemoved(AbilitySystemComponent target) {}
    }
}