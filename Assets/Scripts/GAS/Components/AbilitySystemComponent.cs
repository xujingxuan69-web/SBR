using SBR.GAS.AbilitySystem.Components;
using SBR.GAS.AttributeSystem.Components;
using SBR.GAS.EffectSystem;
using SBR.GAS.EffectSystem.Components;
using UnityEngine;
using SBR.GAS.TagSystem;

namespace SBR.GAS.Components
{
    /// <summary>
    /// A mediator to communicate and fetch component in the owner
    /// Eg: Communicate with 3 mains aspects of the AbilitySystem:
    ///
    /// <see cref="AbilitySystemBehaviour"/>
    /// <see cref="EffectSystemBehaviour"/>
    /// <see cref="AttributeSystemBehaviour"/>
    /// </summary>
    [RequireComponent(typeof(AbilitySystemBehaviour))]
    [RequireComponent(typeof(EffectSystemBehaviour))]
    [RequireComponent(typeof(AttributeSystemBehaviour))]
    public class AbilitySystemComponent : MonoBehaviour
    {
        [field: SerializeField] public TagSystemBehaviour TagSystem { get; private set; }
        [field: SerializeField] public AbilitySystemBehaviour AbilitySystem { get; private set; }
        [field: SerializeField] public AttributeSystemBehaviour AttributeSystem { get; private set; }
        [field: SerializeField] public EffectSystemBehaviour GameplayEffectSystem { get; private set; }

        [SerializeField] private bool _isInitOnAwake = true;

        private void OnValidate()
        {
            if (!TagSystem) TagSystem = gameObject.GetComponent<TagSystemBehaviour>();
            if (!AbilitySystem) AbilitySystem = gameObject.GetComponent<AbilitySystemBehaviour>();
            if (!AttributeSystem) AttributeSystem = gameObject.GetComponent<AttributeSystemBehaviour>();
            if (!GameplayEffectSystem) GameplayEffectSystem = gameObject.GetComponent<EffectSystemBehaviour>();
        }

        protected virtual void Awake()
        {
            if (_isInitOnAwake)
            {
                Init();
            }
        }

        public virtual void Init()
        {
            AttributeSystem.Init();
            GameplayEffectSystem.Owner = this;
            InitChildComponents();
        }
        
        private void InitChildComponents()
        {
            var childComponents = GetComponentsInChildren<IOwnerComponent>();
            foreach (var childComponent in childComponents)
            {
                childComponent.Init(this);
            }
        }

        /// <summary>
        /// Create an effect spec from the effect definition, with this system as the source
        /// </summary>
        /// <param name="effectDef">The <see cref="IGameplayEffectDef"/> that are used to create the spec</param>
        /// <param name="context"></param>
        /// <returns>New effect spec based on the def</returns>
        public GameplayEffectSpec MakeOutgoingSpec(IGameplayEffectDef effectDef,
            GameplayEffectContextHandle context = null)
        {
            if (effectDef == null)
                return new GameplayEffectSpec();

            if (context == null || !context.IsValid())
                context = MakeEffectContext();

            return effectDef.CreateEffectSpec(this, context);
        }

        public GameplayEffectContextHandle MakeEffectContext()
        {
            var context = new GameplayEffectContextHandle(this);
            return context;
        }

        /// <summary>
        /// AbilitySystemComponent.cpp::ApplyGameplayEffectSpecToSelf::line 730
        ///
        /// Create an active effect spec, apply into the system and update the attribute accordingly in this frame
        /// </summary>
        /// <param name="inSpec"></param>
        /// <returns></returns>
        public ActiveGameplayEffect ApplyEffectToSelf(GameplayEffectSpec inSpec)
        {
            if (inSpec == null) return new ActiveGameplayEffect();

            inSpec.Target = this;
            if (!inSpec.CanApply()) return new ActiveGameplayEffect();

            inSpec.CalculateModifierMagnitudes();
            var activeEffectSpec = inSpec.CreateActiveEffectSpec();

            if (activeEffectSpec.TrySelfActiveEffect())
                return activeEffectSpec;

            activeEffectSpec.ExecuteCustomEffectOnApplied(this);
            GameplayEffectSystem.AddActiveEffect(activeEffectSpec);

            return activeEffectSpec;
        }

        public ActiveGameplayEffect ApplyEffectToSelf(IGameplayEffectDef effectDef,
            GameplayEffectContextHandle context = null)
        {
            var spec = MakeOutgoingSpec(effectDef, context);
            return ApplyEffectToSelf(spec);
        }

        public ActiveGameplayEffect ApplyEffectToTarget(AbilitySystemComponent target, IGameplayEffectDef effectDef,
            GameplayEffectContextHandle context = null)
        {
            var spec = MakeOutgoingSpec(effectDef, context);
            return target.ApplyEffectToSelf(spec);
        }
    }
}
