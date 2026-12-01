using System;

namespace SBR.GAS.AbilitySystem
{
    public interface IAbilityContext
    {
    }

    public class NullAbilityContext : IAbilityContext
    {
        public static NullAbilityContext Instance { get; } = new NullAbilityContext();
        private NullAbilityContext() { }
    }
}