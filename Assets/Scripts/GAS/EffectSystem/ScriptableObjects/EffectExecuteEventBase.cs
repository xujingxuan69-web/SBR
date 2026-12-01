using SBR.GAS.EffectSystem;
using UnityEngine;

namespace SBR.GAS.EffectSystem.Components
{
    public abstract class EffectExecuteEventBase : ScriptableObject
    {
        public abstract bool PreExecute(ModifierCallbackData executeData);
        public abstract bool PostExecute(ModifierCallbackData executeData);
    }
}
