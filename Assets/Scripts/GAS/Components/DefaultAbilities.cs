using UnityEngine;
using SBR.GAS.AbilitySystem.ScriptableObjects;

namespace SBR.GAS.Components
{
    public class DefaultAbilities : MonoBehaviour, IOwnerComponent
    {
        [SerializeField]
        private AbilitySO[] _defaultAbilities;

        public void Init(AbilitySystemComponent asc)
        {
            foreach (var ability in _defaultAbilities)
            {
                asc.AbilitySystem.GiveAbility(ability);
            }
        }
    }
}