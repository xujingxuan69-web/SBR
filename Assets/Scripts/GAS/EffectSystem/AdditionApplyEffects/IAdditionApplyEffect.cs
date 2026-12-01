using SBR.GAS.Components;

namespace SBR.GAS.EffectSystem.AdditionApplyEffects
{
    public interface IAdditionApplyEffect
    {
        void OnEffectSpecApplied(AbilitySystemComponent target);
        void OnEffectSpecRemoved(AbilitySystemComponent target);
    }
}