namespace SBR.GAS.EffectSystem.GamplayEffectPolicies
{
    public interface IGameplayEffectPolicy
    {
        ActiveGameplayEffect CreateActiveEffect(GameplayEffectSpec spec);
    }
}