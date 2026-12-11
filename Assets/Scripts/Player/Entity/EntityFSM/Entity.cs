using UnityEngine;
using KinematicCharacterController;
using SBR.GAS.AttributeSystem.Components;
using SBR.GAS.AttributeSystem.ScriptableObjects;

public class Entity : MonoBehaviour, ICharacterController
{
    public ulong playerId;

    #region Inspector
    [field: Header("Component")]
    [field: SerializeField] public Animator anim { get; private set; }
    [field: SerializeField] public KinematicCharacterMotor kcc { get; private set; }
    [field: SerializeField] public AttributeSystemBehaviour attributeSystem { get; private set;  }

    [field: Header("Movement Info")]
    [field: SerializeField] public float horizontalSpeed { get; protected set; } = 0f;
    [field: SerializeField] public float verticalSpeed { get; protected set; } = 0f;

    [field: Header("Collider Detection")]
    [field: SerializeField] public bool isStableGrounded { get; protected set; }
    [field: SerializeField] public bool isUnstableGrounded { get; protected set; }

    [Header("Collider Detection Debug")]
    [SerializeField] protected bool showDebugBox = true;
    #endregion
    #region Properties
    public bool IsMoving => Mathf.Abs(horizontalSpeed) > 0.1f;
    public bool IsStableGrounded => isStableGrounded;
    public bool IsUnstableGrounded => isUnstableGrounded;
    #endregion

    protected virtual void Awake()
    {
        if (!attributeSystem)
            attributeSystem = GetComponent<AttributeSystemBehaviour>();

        if (!attributeSystem)
            Debug.LogError("Entity requires an AttributeSystemBehaviour reference.", this);
    }

    protected virtual void Start()
    {
        kcc.CharacterController = this;
    }

    protected virtual void FixedUpdate()
    {
    }

    public virtual float GetAttributeValue(AttributeSO attribute)
    {
        return attributeSystem.TryGetAttributeValue(attribute, out var value)
        ? value.CurrentValue : 0f;
    }

    #region HorizontalSpeed
    public virtual void SetHorizontalSpeedAs(float _speed)
    {
        horizontalSpeed = Mathf.Clamp(_speed, 
            -GetAttributeValue(attributeSystem.SpeedBackwardMaxLimit),
            GetAttributeValue(attributeSystem.SpeedForwardMaxLimit));
    }

    public virtual void ChangeHorizontalSpeedBy(float _acc)
    {
        horizontalSpeed += _acc * Time.fixedDeltaTime;
        horizontalSpeed = Mathf.Clamp(horizontalSpeed, 
            -GetAttributeValue(attributeSystem.SpeedBackwardMaxLimit),
            GetAttributeValue(attributeSystem.SpeedForwardMaxLimit));
    }
    #endregion
    #region VerticalSpeed
    public virtual void ResetVerticalSpeed()
    {
        verticalSpeed = 0f;
    }

    public virtual void ApplyGravityToVerticalSpeed()
    {
        verticalSpeed += Physics.gravity.y * Time.fixedDeltaTime;
    }

    public virtual void SetJumpToVerticalSpeed()
    {
        verticalSpeed = GetAttributeValue(attributeSystem.JumpForce);
    }

    public virtual void AddVerticalSpeed(float _verticalSpeed)
    {
        verticalSpeed += _verticalSpeed;
    }

    public virtual void SetVerticalSpeed(float _verticalSpeed)
    {
        verticalSpeed = _verticalSpeed;
    }

    #endregion
    #region KCC
    public virtual void UpdateRotation(ref Quaternion currentRotation, float deltaTime)
    {
    }

    public virtual void UpdateVelocity(ref Vector3 currentVelocity, float deltaTime)
    {
        currentVelocity = transform.forward * horizontalSpeed;
        currentVelocity.y = verticalSpeed;
    }

    public virtual void BeforeCharacterUpdate(float deltaTime)
    {
    }

    public virtual void PostGroundingUpdate(float deltaTime)
    {
        var grounding = kcc.GroundingStatus;
        isStableGrounded = grounding.IsStableOnGround;
        isUnstableGrounded = grounding.FoundAnyGround && !grounding.IsStableOnGround;
    }

    public virtual void AfterCharacterUpdate(float deltaTime)
    {
    }

    public virtual bool IsColliderValidForCollisions(Collider coll)
    {
        return true;
    }

    public virtual void OnGroundHit(Collider hitCollider, Vector3 hitNormal, Vector3 hitPoint, ref HitStabilityReport hitStabilityReport)
    {
    }

    public virtual void OnMovementHit(Collider hitCollider, Vector3 hitNormal, Vector3 hitPoint, ref HitStabilityReport hitStabilityReport)
    {
    }

    public virtual void ProcessHitStabilityReport(Collider hitCollider, Vector3 hitNormal, Vector3 hitPoint, Vector3 atCharacterPosition, Quaternion atCharacterRotation, ref HitStabilityReport hitStabilityReport)
    {
    }

    public virtual void OnDiscreteCollisionDetected(Collider hitCollider)
    {
    }
    #endregion

    protected virtual void OnDrawGizmos()
    {
        if (!showDebugBox) return;
    }
}
