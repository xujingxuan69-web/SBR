using System;
using SBR.GAS.AttributeSystem;

namespace SBR.GAS.EffectSystem
{
    [Serializable]
    public class EffectDetails
    {
        public EffectAttributeModifier[] Modifiers = Array.Empty<EffectAttributeModifier>();
        public EModifierType StackingType = EModifierType.Core;
    }
}