using UnityEngine;
using KinematicCharacterController;

public class Horse : Entity
{
    #region Inspector
    [field: MergeHeader("Movement Info")]
    [field: SerializeField] protected float maxTurnSpeed { get; private set; } = 150f;
    [field: SerializeField] protected float minTurnSpeed { get; private set; } = 40f;

    [SerializeField, Min(0f)] private float stationaryTurnSpeed = 50f;
    public float TurnYawRate { get; private set; }
    internal float StationaryYawRate => turnInput * stationaryTurnSpeed;

    [MergeHeader("Jump Info")]
    [SerializeField] private float minJumpForceRate;
    [SerializeField, Min(0f)] private float airVelocitySharpness = 4f;

    [Header("Slope Movement")]
    [SerializeField, Min(0f)] private float groundVelocitySharpness = 15f;
    [SerializeField, Min(0f)] private float steepSlopeContactGraceTime = 0.12f;
    [SerializeField, Min(0f)] private float groundedStateGraceTime = 0.12f;

    [MergeHeader("Collision Detection")]
    [SerializeField] private LayerMask obstacleLayer;
    [SerializeField, Tooltip("Animated head transform used as the obstacle detection anchor.")] private Transform obstacleCheckOrigin;
    internal Transform ObstacleCheckOrigin => obstacleCheckOrigin;
    [SerializeField, Tooltip("Additional offset from the head anchor, expressed in horse-local axes.")] private Vector3 obstacleCheckSphereOffset;
    [field: SerializeField] public float obstacleCheckSphereRadius { get; private set; } = 0.6f;

    [field: Header("Other")]
    [field: SerializeField] public HorseInputReader InputReader { get; private set; }
    #endregion
    #region RuntimeData
    private float turnInput = 0f;
    private float previousTurnInput, signedTurnSpeed;
    private bool reversingSteering;
    private HorseLocomotionFootController footPlanner;
    private bool jumpVelocityPending;
    private const float RejumpRecovery = 0.5f;
    private const float MaxRejumpLoss = 0.15f;
    private float stableAfterJump = RejumpRecovery;
    private bool landedAfterJump;
    private const float JumpLiftFraction = 0.25f;
    private float remainingJumpLift;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
    private float appliedJumpLift;
#endif
    internal float VerticalSpeedBeforeSweep { get; private set; }
    private bool airborneSweep;
    private Vector3 steepSlopeUphillDirection;
    private float lastSteepSlopeContactTime = float.NegativeInfinity;
    private float lastGroundContactTime = float.NegativeInfinity;

    private Collider[] obstacleHitBuffer = new Collider[10];

    public Quaternion shareRotation { get; private set; }
    #endregion
    #region Action
    public event System.Action onObstacleInFront;
    public event System.Action onObstacleClear;
    public event System.Action<float> onTurn;
    #endregion
    #region State
    public EntityStateMachine<Horse> stateMachine { get; private set; }

    public HorseGroundedState groundedState { get; private set; }
    public HorseJumpState jumpState { get; private set; }
    public HorseState deathState { get; private set; }
    public HorseAirState airState { get; private set; }
    #endregion

    public bool IsBlockedBySteepSlope =>
        stateMachine != null && stateMachine.currentState != jumpState &&
        Time.time - lastSteepSlopeContactTime <= steepSlopeContactGraceTime;

    public bool HasGroundingGrace =>
        stateMachine != null && stateMachine.currentState != jumpState &&
        Time.time - lastGroundContactTime <= groundedStateGraceTime;

    protected override void Awake()
    {
        base.Awake();
        footPlanner = GetComponent<HorseLocomotionFootController>();
        stateMachine = new EntityStateMachine<Horse>();

        groundedState = new HorseGroundedState(this, stateMachine, "Grounded");
        jumpState = new HorseJumpState(this, stateMachine, "Air");
        deathState = new HorseState(this, stateMachine, "Death");
        airState = new HorseAirState(this, stateMachine, "Air");
    }

    protected override void Start()
    {
        base.Start();
        stateMachine.Initialize(groundedState);
    }

    // Resolve landing damage after KCC contact and before buffered jumps.
    internal event System.Action BeforeStateTick;

    protected override void FixedUpdate()
    {
        BeforeStateTick?.Invoke();
        stateMachine.currentState.FixedUpdate();
        base.FixedUpdate();
    }

    internal void StopForRaceReset(bool dead)
    {
        InputReader.enabled = false;
        stableAfterJump = RejumpRecovery;
        landedAfterJump = false;
        jumpVelocityPending = false;
        remainingJumpLift = 0f;
        SetTurnInput(0);
        SetHorizontalSpeedAs(0);
        kcc.BaseVelocity = Vector3.zero;
        ResetVerticalSpeed();
        var next = dead ? deathState : (HorseState)groundedState;
        if (stateMachine.currentState != next)
            stateMachine.ChangeState(next);
        if (!dead)
        {
            anim.SetFloat("GroundSpeed", 0f);
            anim.Play("Base Layer.Ground", 0, 0f);
            InputReader.enabled = true;
        }
    }

    public override void SetJumpToVerticalSpeed()
    {
        float verticalSpeedRate = Mathf.Clamp(horizontalSpeed / GetAttributeValue(attributeSystem.SpeedForwardMaxLimit), minJumpForceRate, 1);
        verticalSpeed = GetAttributeValue(attributeSystem.JumpForce) * verticalSpeedRate;
        // Compute launch height at the incoming speed, then pay the horizontal cost once.
        if (stableAfterJump < RejumpRecovery)
        {
            float loss = Mathf.SmoothStep(MaxRejumpLoss, 0f, stableAfterJump / RejumpRecovery);
            horizontalSpeed *= 1f - loss;
        }
        stableAfterJump = 0f;
        landedAfterJump = false;
        jumpVelocityPending = true;
    }

    internal float ForwardSpeedCap { get; set; } = float.PositiveInfinity;
    private bool FrontBlocked => IsStableGrounded &&
        Time.fixedTime - frontBlockTime <= 2f * Time.fixedDeltaTime &&
        Vector3.Dot(kcc.CharacterForward, frontBlockNormal) <= -0.5f;
    internal float EffectiveForwardCap => Mathf.Min(GetAttributeValue(attributeSystem.SpeedForwardMaxLimit),
        FrontBlocked ? Mathf.Min(ForwardSpeedCap, InitialWalkSpeed) : ForwardSpeedCap);
    internal float RigScale => anim ? anim.transform.localScale.x : 1f;
    internal float InitialWalkSpeed { get; private set; }
    internal float InitialRunSpeed { get; private set; }

    internal void EnsureSpeedReferences()
    {
        if (InitialRunSpeed > 0f) return;
        var stats = GetComponent<SBR.GAS.AttributeSystem.Components.StatsInitializer>();
        if (!stats) return;
        InitialWalkSpeed = stats.GetInitialValue(attributeSystem.SpeedForwardMinLimit);
        InitialRunSpeed = stats.GetInitialValue(attributeSystem.SpeedForwardMaxLimit);
    }

    public override void ChangeHorizontalSpeedBy(float _acc)
    {
        float nextSpeed = horizontalSpeed + _acc * Time.fixedDeltaTime;
        if (nextSpeed > ForwardSpeedCap)
        {
            float braking = GetAttributeValue(attributeSystem.Deceleration);
            float limit = Mathf.Max(ForwardSpeedCap, horizontalSpeed - braking * Time.fixedDeltaTime);
            nextSpeed = Mathf.Min(nextSpeed, limit);
        }
        EnsureSpeedReferences();
        if (nextSpeed > InitialWalkSpeed && FrontBlocked)
        {
            float braking = GetAttributeValue(attributeSystem.AccelerationBackward);
            float limit = Mathf.Max(InitialWalkSpeed, horizontalSpeed - braking * Time.fixedDeltaTime);
            nextSpeed = Mathf.Min(nextSpeed, limit);
        }
        horizontalSpeed = Mathf.Clamp(nextSpeed,
            -GetAttributeValue(attributeSystem.SpeedBackwardMaxLimit), 
            GetAttributeValue(attributeSystem.SpeedForwardMaxLimit));
    }

    public void SetTurnInput(float _turnInput) => turnInput = Mathf.Clamp(_turnInput, -1f, 1f);


    public override void PostGroundingUpdate(float deltaTime)
    {
        base.PostGroundingUpdate(deltaTime);

        if (!jumpVelocityPending && stableAfterJump < RejumpRecovery)
        {
            if (IsStableGrounded)
            {
                // A buffered jump on the first contact has spent zero time on the ground.
                if (landedAfterJump && kcc.LastGroundingStatus.IsStableOnGround)
                    stableAfterJump = Mathf.Min(RejumpRecovery, stableAfterJump + deltaTime);
                landedAfterJump = true;
            }
            else if (landedAfterJump && !IsUnstableGrounded)
            {
                // Leaving a ledge without taking off starts an ordinary fall.
                stableAfterJump = RejumpRecovery;
                landedAfterJump = false;
            }
        }

        if (stateMachine.currentState != jumpState &&
            (IsStableGrounded || IsUnstableGrounded || IsBlockedBySteepSlope))
        {
            lastGroundContactTime = Time.time;
        }
    }

    private Collider blockedStep;
    private float frontBlockTime = float.NegativeInfinity;
    private Vector3 frontBlockNormal;
    private float blockedStepTime = float.NegativeInfinity;
    internal bool IsBlockedStep(Collider surface) =>
        surface == blockedStep && Time.fixedTime - blockedStepTime <= 2f * Time.fixedDeltaTime;

    public override void OnMovementHit(Collider hitCollider, Vector3 hitNormal, Vector3 hitPoint,
        ref HitStabilityReport hitStabilityReport)
    {
        base.OnMovementHit(hitCollider, hitNormal, hitPoint, ref hitStabilityReport);
        if (!hitStabilityReport.IsStable && Mathf.Abs(Vector3.Dot(hitNormal, kcc.CharacterUp)) < .1f)
        {
            blockedStep = hitCollider;
            blockedStepTime = Time.fixedTime;
            // Keep frontal contact separate so a side hit in the same step cannot overwrite it.
            if (Vector3.Dot(kcc.CharacterForward, hitNormal) <= -0.5f)
            {
                frontBlockNormal = hitNormal;
                frontBlockTime = Time.fixedTime;
            }
        }
        /*if (stateMachine != null && stateMachine.currentState == jumpState)
            return;

        float slopeAngle = Vector3.Angle(kcc.CharacterUp, hitNormal);
        if (slopeAngle <= kcc.MaxStableSlopeAngle || slopeAngle >= 89f)
            return;

        Vector3 horizontalNormal = Vector3.ProjectOnPlane(hitNormal, kcc.CharacterUp);
        if (horizontalNormal.sqrMagnitude <= 0.0001f)
            return;

        Vector3 uphillDirection = -horizontalNormal.normalized;
        if (Vector3.Dot(kcc.BaseVelocity, uphillDirection) <= 0.01f)
            return;

        steepSlopeUphillDirection = uphillDirection;
        lastSteepSlopeContactTime = Time.time;*/
    }

    #region KCC
    public override void UpdateRotation(ref Quaternion currentRotation, float deltaTime)
    {
        base.UpdateRotation(ref currentRotation, deltaTime);
        UpdateTurnRotation(ref currentRotation, deltaTime);
        shareRotation = currentRotation;
    }

    private void UpdateTurnRotation(ref Quaternion currentRotation, float deltaTime)
    {
        float speedRatio = Mathf.Clamp01(Mathf.Abs(horizontalSpeed) / GetAttributeValue(attributeSystem.SpeedForwardMaxLimit));
        float turnSpeed = IsStableGrounded ? Mathf.Lerp(minTurnSpeed, maxTurnSpeed, speedRatio) : minTurnSpeed * 0.5f;

        bool grounded = IsStableGrounded && stateMachine.currentState == groundedState;
        if (!IsMoving && grounded)
            turnSpeed = stationaryTurnSpeed;
        float target = horizontalSpeed < -0.1f ? -turnSpeed : turnSpeed;
        // Only blend a held steering input across the reverse boundary.
        reversingSteering = grounded && previousTurnInput * turnInput > 0f &&
            (reversingSteering || signedTurnSpeed * target < 0f);
        signedTurnSpeed = reversingSteering
            ? Mathf.MoveTowards(signedTurnSpeed, target, 300f * deltaTime) : target;
        reversingSteering &= signedTurnSpeed != target;
        previousTurnInput = grounded ? turnInput : 0f;
        TurnYawRate = turnInput * signedTurnSpeed;
        currentRotation = Quaternion.AngleAxis(TurnYawRate * deltaTime, Vector3.up) * currentRotation;
        //四元数Quaternion表示旋转的行为，如这里的Quaternion.AngleAxis就表示根据Vector3.up所在的Y轴，旋转yaw度，也就是在XZ平面顺时针旋转yaw度
        //四元数相乘，就表示旋转的叠加，但是旋转顺序的不同，就会导致结果不同
        //举个例子，空间坐标系如下：朝前是X轴，朝右是Y轴，朝上是Z轴
        //目前一个向量从原点出发朝向X轴，即(1,0,0)，现在有两个动作：①绕Y轴逆时针旋转90°；②绕X轴逆时针旋转90°
        //这两个动作的叠加，如果①*②，会出现(0,1,0)，如果是②*①，则会出现(0,0,1)
        //这里把currentRotation放右边，就是先按照初始的当前坐标轴（世界坐标轴）进行左右旋转，再叠加自身的旋转
        //如果是currentRotation * Quaternion.AngleAxis(yaw, Vector3.up)，则是在自身的旋转上叠加当前坐标轴旋转，这样可能导致旋转错误

        onTurn?.Invoke(turnSpeed > 0f ? Mathf.Clamp(TurnYawRate / turnSpeed, -1f, 1f) : 0f);
    }

    public override void UpdateVelocity(ref Vector3 currentVelocity, float deltaTime)
    {
        var grounding = kcc.GroundingStatus;
        bool justJumped = jumpVelocityPending;
        airborneSweep = justJumped || !grounding.IsStableOnGround;
        if (!airborneSweep)
            remainingJumpLift = 0f;
        bool blockedBySteepSlope = !justJumped && IsBlockedBySteepSlope;

        if (justJumped)
        {
            currentVelocity = transform.forward * horizontalSpeed;
            currentVelocity.y = verticalSpeed;
            remainingJumpLift = Mathf.Max(0f, verticalSpeed) * JumpLiftFraction;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            appliedJumpLift = 0f;
#endif
            jumpVelocityPending = false;
        }

        // Slope-following velocity can contain upward Y; discard it when walking off a slope.
        if (!justJumped && kcc.LastGroundingStatus.IsStableOnGround && !grounding.IsStableOnGround &&
            currentVelocity.y > 0f)
        {
            currentVelocity.y = 0f;
        }

        if (!justJumped && grounding.IsStableOnGround && !blockedBySteepSlope)
        {
            float groundSpeed = horizontalSpeed;
            if (groundSpeed < 0f && footPlanner && footPlanner.isActiveAndEnabled)
                groundSpeed = Mathf.Max(groundSpeed, -footPlanner.BackingSpeedLimit);
            Vector3 targetVelocity = kcc.GetDirectionTangentToSurface(
                transform.forward, grounding.GroundNormal) * groundSpeed;

            if (currentVelocity.sqrMagnitude > 0.0001f)
            {
                currentVelocity = kcc.GetDirectionTangentToSurface(
                    currentVelocity, grounding.GroundNormal) * currentVelocity.magnitude;
            }

            float blend = 1f - Mathf.Exp(-groundVelocitySharpness * deltaTime);
            currentVelocity = Vector3.Lerp(currentVelocity, targetVelocity, blend);
            verticalSpeed = 0f;
            return;
        }

        bool unstableGround = grounding.FoundAnyGround && !grounding.IsStableOnGround;
        if (!justJumped && (unstableGround || blockedBySteepSlope))
        {
            Vector3 uphillDirection = blockedBySteepSlope
                ? steepSlopeUphillDirection
                : -Vector3.ProjectOnPlane(grounding.GroundNormal, kcc.CharacterUp).normalized;

            if (uphillDirection.sqrMagnitude > 0.0001f)
            {
                uphillDirection.Normalize();
                float verticalVelocity = Vector3.Dot(currentVelocity, kcc.CharacterUp);
                if (blockedBySteepSlope && verticalVelocity > 0f)
                    verticalVelocity = 0f;
                Vector3 desiredVelocity = transform.forward * horizontalSpeed;
                float uphillVelocity = Vector3.Dot(desiredVelocity, uphillDirection);
                if (uphillVelocity > 0f)
                    desiredVelocity -= uphillDirection * uphillVelocity;

                currentVelocity = desiredVelocity + kcc.CharacterUp * verticalVelocity;
            }

        }

        if (!justJumped && !unstableGround && !blockedBySteepSlope)
        {
            Vector3 up = kcc.CharacterUp;
            Vector3 forward = Vector3.ProjectOnPlane(kcc.CharacterForward, up).normalized;
            Vector3 horizontalVelocity = Vector3.ProjectOnPlane(currentVelocity, up);
            Vector3 targetHorizontalVelocity = forward * horizontalSpeed;
            float airSteerBlend = 1f - Mathf.Exp(-airVelocitySharpness * deltaTime);

            horizontalVelocity = Vector3.Lerp(horizontalVelocity, targetHorizontalVelocity, airSteerBlend);
            currentVelocity = horizontalVelocity + Vector3.Project(currentVelocity, up);
        }

        // Scale only the horse's gravity with its launch velocity to preserve airtime.
        currentVelocity += Physics.gravity * (RigScale * deltaTime);
        verticalSpeed = currentVelocity.y;
        VerticalSpeedBeforeSweep = Vector3.Dot(currentVelocity, kcc.CharacterUp);
    }

    public override void AfterCharacterUpdate(float deltaTime)
    {
        base.AfterCharacterUpdate(deltaTime);
        if (!airborneSweep)
            return;

        // Only rising jumps can turn a collision into lift. A fall may still be cushioned.
        Vector3 up = kcc.CharacterUp;
        float before = VerticalSpeedBeforeSweep;
        float after = Vector3.Dot(kcc.BaseVelocity, up);
        if (before <= 0f)
            remainingJumpLift = 0f;

        float extra = after - Mathf.Max(0f, before);
        if (extra > 0f)
        {
            float allowed = Mathf.Min(extra, remainingJumpLift);
            remainingJumpLift -= allowed;
            kcc.BaseVelocity -= up * (extra - allowed);
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (allowed > 0f)
            {
                appliedJumpLift += allowed;
                Debug.Log($"[HorseJumpLift] t={Time.fixedTime:F3} pos={kcc.TransientPosition:F2} " +
                    $"before={before:F3} after={Vector3.Dot(kcc.BaseVelocity, up):F3} " +
                    $"gain={allowed:F4} total={appliedJumpLift:F4} remaining={remainingJumpLift:F4}", this);
            }
#endif
        }
        verticalSpeed = kcc.BaseVelocity.y;
    }
    #endregion

    #region ObstacleDetection
    internal Transform IgnoredHeadObstacleRoot { get; set; }

    public int GetObstacleInFront()
    {
        int hitCount = Physics.OverlapSphereNonAlloc(
            GetObstacleDetectCenter(), obstacleCheckSphereRadius, obstacleHitBuffer, obstacleLayer);
        int supportedCount = 0;

        for (int i = 0; i < hitCount; i++)
        {
            Collider hit = obstacleHitBuffer[i];
            if (!SupportsClosestPoint(hit) || hit.transform.IsChildOf(transform) ||
                (IgnoredHeadObstacleRoot && hit.transform.IsChildOf(IgnoredHeadObstacleRoot)))
                continue;

            obstacleHitBuffer[supportedCount++] = hit;
        }

        return supportedCount;
    }

    private static bool SupportsClosestPoint(Collider collider) =>
        collider is BoxCollider || collider is SphereCollider || collider is CapsuleCollider ||
        collider is MeshCollider meshCollider && meshCollider.convex;

    public bool IsObstacleInFront() => IsObstacleInFront(out _);

    internal bool IsObstacleInFront(out int count)
    {
        count = GetObstacleInFront();
        if (count > 0)
        {
            onObstacleInFront?.Invoke();
            return true;
        }
        else
        {
            onObstacleClear?.Invoke();
            return false;
        }
    }
    public Collider[] GetObstacleHitBuffer() => obstacleHitBuffer;
    public Vector3 GetObstacleDetectCenter()
    {
        Vector3 anchor = obstacleCheckOrigin ? obstacleCheckOrigin.position : transform.position;
        return anchor + transform.rotation * obstacleCheckSphereOffset;
    }
    #endregion

    protected override void OnDrawGizmos()
    {
        base.OnDrawGizmos();

        Vector3 center = GetObstacleDetectCenter();

        Gizmos.color = Color.green;
        Gizmos.DrawWireSphere(center, obstacleCheckSphereRadius);
        Gizmos.DrawSphere(center, 0.08f);
    }
}
