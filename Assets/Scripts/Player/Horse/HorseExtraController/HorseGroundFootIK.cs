using UnityEngine;
using UnityEngine.Animations.Rigging;

[DefaultExecutionOrder(10000)]
public sealed class HorseGroundFootIK : MonoBehaviour
{
    [SerializeField] private HorseFootPoseReader[] feet = new HorseFootPoseReader[4];
    [SerializeField] private Vector3[] ikTargetOffsets = new Vector3[4];
    [SerializeField] private LayerMask groundMask = 1 << 16;
    [SerializeField, Min(0.01f)] private float rayStartHeight = 0.5f;
    [SerializeField, Min(0.01f)] private float rayLength = 1.5f;
    [SerializeField, Min(0f)] private float groundProbeHalfLength = 0.08f;
    [SerializeField, Min(0.001f)] private float groundProbeRadius = 0.06f;
    [SerializeField, Min(0f)] private float maxGroundSampleHeightDifference = 0.12f;
    [SerializeField, Range(0f, 90f)] private float maxGroundSampleNormalAngle = 20f;
    [SerializeField, Min(0f)] private float singleRayContactDistance = 0.025f;
    [SerializeField, Min(0.01f)] private float maxGroundDistance = 0.35f;
    [SerializeField, Min(0f)] private float groundExitDistance = 0.35f;
    [SerializeField, Min(0.01f)] private float maxStanceDrift = 0.2f;
    [SerializeField, Range(0f, 90f)] private float maxGroundSlopeAngle = 60f;
    [SerializeField] private float footHeight = 0.02f;
    [SerializeField, Range(0f, 1f)] private float weight = 1f;
    [SerializeField, Min(0f)] private float contactConfirmTime = 0.04f;
    [SerializeField, Min(0f)] private float contactLostGraceTime = 0.06f;
    [SerializeField, Min(0f)] private float maxSeparatingSpeedForContact = 0.14f;
    [SerializeField, Min(0f)] private float contactSpeedHysteresis = 0.08f;
    [SerializeField, Min(0f)] private float minimumSeparationDistanceForSpeed = 0.003f;
    [SerializeField, Min(0f)] private float liftoffConfirmTime = 0.04f;
    [SerializeField, Min(0f)] private float ikBlendSpeed = 6f;
    [SerializeField, Min(0.01f)] private float maxGroundCorrectionDistance = 0.35f;
    [SerializeField, Min(0f)] private float legReachMargin = 0.02f;
    [SerializeField] private bool debugOnPoseReader;
    [SerializeField] private bool debugOnFootIK;
    [SerializeField] private bool debugOnFootIKTarget;
    [SerializeField] private bool gizmosOnPoseReader = true;
    [SerializeField] private bool gizmosOnFootIK = true;

    private enum FootContactPhase
    {
        Swing,
        ContactCandidate,
        Stance,
        Release
    }

    private struct FootRuntimeState
    {
        public FootContactPhase phase;
        public float candidateTime;
        public float lostGroundTime;
        public float liftoffTime;
        public float ikBlend;
        public bool hasSupportTarget;
        public bool hasLiftedSinceRelease;
        public bool hasPreviousProbe;
        public Vector3 previousProbePosition;
        public int previousProbeSampleVersion;
        public float previousProbeSampleTime;
        public bool hasPreviousTarget;
        public Vector3 previousTargetPosition;
        public float maxTargetWriteStep;
        public FootContactPhase maxTargetWritePhase;
        public Transform supportTransform;
        public Vector3 supportLocalPoint;
        public Vector3 supportLocalNormal;
        public Vector3 supportWorldPoint;
        public Vector3 supportWorldNormal;
        public Vector3 supportLocalTargetOffset;
        public Vector3 supportWorldTargetOffset;
        public Vector3 supportCorrection;
    }

    private struct GroundSample
    {
        public Vector3 point;
        public Vector3 normal;
        public float distance;
        public Collider collider;
        public int sampleCount;
        public bool usedSphereCast;
        public int rayHitCount;
        public int validRayCount;
        public bool sphereHit;
        public bool sphereValid;
        public bool hitCenter;
        public bool hitFront;
        public bool hitBack;
        public bool validCenter;
        public bool validFront;
        public bool validBack;
        public RaycastHit centerHit;
        public RaycastHit frontHit;
        public RaycastHit backHit;
        public RaycastHit sphereHitInfo;
    }

    public bool DebugOnPoseReader => debugOnPoseReader;
    public bool DebugOnFootIKTarget => debugOnFootIKTarget;
    public bool GizmosOnPoseReader => gizmosOnPoseReader;

    private Horse horse;
    private FootRuntimeState[] footStates;
    private Vector3[] latestBodyGroundTargets;
    private bool[] latestBodyGroundTargetValid;
    private Vector3[] latestGroundSamplePoints;
    private bool[] latestGroundSampleValid;
    private float nextDiagnosticTime;
    private float[] nextTargetDiagnosticTimes;

    private void Awake()
    {
        horse = GetComponentInParent<Horse>();
        EnsureFootStates();
    }

    // Keep target writes in the fixed step; HorseFootPoseReader applies them before rig evaluation.
    private void FixedUpdate()
    {
        if (feet == null)
            return;

        EnsureFootStates();
        System.Array.Clear(latestBodyGroundTargetValid, 0, latestBodyGroundTargetValid.Length);
        System.Array.Clear(latestGroundSampleValid, 0, latestGroundSampleValid.Length);
        bool allowGroundIK = !IsInAirState();

        for (int i = 0; i < feet.Length; i++)
        {
            HorseFootPoseReader foot = feet[i];
            if (!foot || !foot.Leg1Transform || !foot.Leg2Transform ||
                !foot.Leg3Transform || !foot.FootTransform || !foot.IKTarget)
            {
                LogDiagnostic($"foot[{i}] reader or bone reference is missing");
                continue;
            }

            UpdateFoot(i, foot, ref footStates[i], allowGroundIK, Time.fixedDeltaTime);
        }
    }

    private void EnsureFootStates()
    {
        if (footStates == null || footStates.Length != feet.Length)
            footStates = new FootRuntimeState[feet.Length];
        if (latestBodyGroundTargets == null || latestBodyGroundTargets.Length != feet.Length)
        {
            latestBodyGroundTargets = new Vector3[feet.Length];
            latestBodyGroundTargetValid = new bool[feet.Length];
            latestGroundSamplePoints = new Vector3[feet.Length];
            latestGroundSampleValid = new bool[feet.Length];
        }
        if (nextTargetDiagnosticTimes == null || nextTargetDiagnosticTimes.Length != feet.Length)
            nextTargetDiagnosticTimes = new float[feet.Length];
    }

    public bool TryGetBodyGroundFrame(out Vector3 supportPoint, out Vector3 slopeForward)
    {
        supportPoint = Vector3.zero;
        slopeForward = Vector3.zero;
        if (feet == null || footStates == null || feet.Length < 4)
            return false;

        Vector3 frontPoints = Vector3.zero;
        Vector3 rearPoints = Vector3.zero;
        int frontCount = 0;
        int rearCount = 0;
        for (int i = 0; i < footStates.Length; i++)
        {
            FootRuntimeState state = footStates[i];
            if (!state.hasSupportTarget || state.ikBlend < 0.5f ||
                state.phase != FootContactPhase.Stance)
                continue;

            Vector3 plantedPoint = GetSupportPoint(state);
            if (i < 2)
            {
                frontPoints += plantedPoint;
                frontCount++;
            }
            else if (i < 4)
            {
                rearPoints += plantedPoint;
                rearCount++;
            }
        }

        if (frontCount == 0 || rearCount == 0)
        {
            frontPoints = Vector3.zero;
            rearPoints = Vector3.zero;
            frontCount = 0;
            rearCount = 0;
            for (int i = 0; i < latestGroundSampleValid.Length; i++)
            {
                if (!latestGroundSampleValid[i])
                    continue;

                if (i < 2)
                {
                    frontPoints += latestGroundSamplePoints[i];
                    frontCount++;
                }
                else
                {
                    rearPoints += latestGroundSamplePoints[i];
                    rearCount++;
                }
            }

            if (frontCount == 0 || rearCount == 0)
                return false;
        }

        Vector3 up = GetCharacterUp();
        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
        Vector3 frontCenter = frontPoints / frontCount;
        Vector3 rearCenter = rearPoints / rearCount;
        Vector3 frontToRear = frontCenter - rearCenter;
        float run = Vector3.Dot(frontToRear, forward);
        if (Mathf.Abs(run) < 0.1f)
            return false;

        float rise = Vector3.Dot(frontToRear, up);
        slopeForward = (forward + up * (rise / run)).normalized;
        supportPoint = (frontCenter + rearCenter) * 0.5f;
        return true;
    }

    public bool TryGetReachBasedBodyHeightOffset(float currentOffset, float maxOffset, out float targetOffset)
    {
        targetOffset = 0f;
        if (feet == null || footStates == null || feet.Length < 4)
            return false;

        int supportingFootCount = 0;
        for (int i = 0; i < feet.Length; i++)
        {
            if (latestBodyGroundTargetValid[i])
                supportingFootCount++;
        }

        if (supportingFootCount < 2)
            return false;

        Vector3 up = GetCharacterUp();
        if (EvaluateBodyHeightReachError(0f, currentOffset, up) <= 0.000001f)
            return true;

        float minOffset = -maxOffset;
        float maxAllowedOffset = maxOffset;
        for (int i = 0; i < 16; i++)
        {
            float left = Mathf.Lerp(minOffset, maxAllowedOffset, 1f / 3f);
            float right = Mathf.Lerp(minOffset, maxAllowedOffset, 2f / 3f);
            if (EvaluateBodyHeightReachError(left, currentOffset, up) <=
                EvaluateBodyHeightReachError(right, currentOffset, up))
                maxAllowedOffset = right;
            else
                minOffset = left;
        }

        targetOffset = (minOffset + maxAllowedOffset) * 0.5f;
        return true;
    }

    private float EvaluateBodyHeightReachError(float candidateOffset, float currentOffset, Vector3 up)
    {
        float totalError = 0f;
        for (int i = 0; i < feet.Length; i++)
        {
            HorseFootPoseReader foot = feet[i];
            if (!latestBodyGroundTargetValid[i] || !foot ||
                !foot.Leg1Transform || !foot.Leg2Transform || !foot.Leg3Transform)
                continue;

            Vector3 leg1 = foot.Leg1Transform.position;
            float upperLength = Vector3.Distance(leg1, foot.Leg2Transform.position);
            float lowerLength = Vector3.Distance(foot.Leg2Transform.position, foot.Leg3Transform.position);
            float margin = Mathf.Min(legReachMargin, Mathf.Min(upperLength, lowerLength) * 0.5f);
            float maxReach = upperLength + lowerLength - margin;
            if (maxReach <= 0.0001f)
                continue;

            Vector3 target = latestBodyGroundTargets[i];
            Vector3 legRootAtBaseHeight = leg1 - up * currentOffset;
            Vector3 targetDelta = target - legRootAtBaseHeight;
            float verticalDistance = Vector3.Dot(targetDelta, up);
            Vector3 horizontalDelta = targetDelta - up * verticalDistance;
            if (horizontalDelta.sqrMagnitude >= maxReach * maxReach)
                continue;

            Vector3 adjustedLegRoot = legRootAtBaseHeight + up * candidateOffset;
            float excessReach = Mathf.Max(0f, Vector3.Distance(adjustedLegRoot, target) - maxReach);
            totalError += excessReach * excessReach;
        }

        return totalError;
    }

    private Vector3 GetCharacterUp() => horse ? horse.transform.up : transform.up;
    private Vector3 GetCharacterForward() => horse ? horse.transform.forward : transform.forward;

    private bool IsInAirState()
    {
        if (!horse || horse.stateMachine == null || horse.stateMachine.currentState == null)
            return false;

        return horse.stateMachine.currentState == horse.jumpState ||
               horse.stateMachine.currentState == horse.airState;
    }

    private void UpdateFoot(int index, HorseFootPoseReader foot, ref FootRuntimeState state,
        bool allowGroundIK, float deltaTime)
    {
        Vector3 fallback = foot.HasSampledPose
            ? foot.SampledLeg3Position
            : foot.Leg3Transform.position;
        Vector3 probePosition = foot.HasSampledPose
            ? foot.SampledFootPosition
            : foot.FootTransform.position;

        bool hasGroundSample = TryGetGroundSample(probePosition, out GroundSample sample);
        Vector3 velocityNormal = state.hasSupportTarget
            ? GetSupportNormal(state)
            : hasGroundSample ? sample.normal : GetSupportNormal(state);
        int poseVersion = foot.SampledPoseVersion;
        bool newProbeSample = poseVersion < 0 || poseVersion != state.previousProbeSampleVersion;
        float probeSampleDeltaTime = poseVersion < 0
            ? deltaTime
            : foot.SampledPoseTime - state.previousProbeSampleTime;
        float separatingDistance = 0f;
        float separatingSpeed = 0f;
        if (state.hasPreviousProbe && newProbeSample && probeSampleDeltaTime > 0f &&
            (poseVersion < 0 || state.previousProbeSampleVersion >= 0))
        {
            separatingDistance = Vector3.Dot(probePosition - state.previousProbePosition, velocityNormal);
            if (separatingDistance > minimumSeparationDistanceForSpeed)
                separatingSpeed = separatingDistance / probeSampleDeltaTime;
        }
        if (newProbeSample)
        {
            state.previousProbePosition = probePosition;
            state.previousProbeSampleVersion = poseVersion;
            state.previousProbeSampleTime = poseVersion < 0 ? Time.time : foot.SampledPoseTime;
            state.hasPreviousProbe = true;
        }

        Vector3 targetOffset = ikTargetOffsets != null && index < ikTargetOffsets.Length
            ? transform.TransformVector(ikTargetOffsets[index])
            : Vector3.zero;
        bool withinGroundDistance = hasGroundSample &&
                                    sample.distance >= -maxGroundDistance &&
                                    sample.distance <= maxGroundDistance;
        latestGroundSampleValid[index] = withinGroundDistance;
        if (withinGroundDistance)
            latestGroundSamplePoints[index] = sample.point;
        bool withinContactDistance = hasGroundSample &&
                                     sample.distance <= Mathf.Max(singleRayContactDistance, footHeight);
        float separatingSpeedLimit = maxSeparatingSpeedForContact;
        if (state.phase == FootContactPhase.ContactCandidate)
            separatingSpeedLimit += contactSpeedHysteresis;
        bool separatingSpeedAllowed = separatingSpeed <= separatingSpeedLimit;
        Vector3 candidateCorrection = hasGroundSample
            ? GetGroundCorrection(probePosition, sample)
            : Vector3.zero;
        bool candidateTargetReachable = hasGroundSample &&
                                        IsTargetReachable(foot, fallback + targetOffset + candidateCorrection);
        bool penetrationEmergency = withinGroundDistance && candidateTargetReachable &&
                                    sample.distance < -Mathf.Max(0.01f, footHeight) &&
                                    separatingSpeedAllowed;
        bool candidate = allowGroundIK && withinGroundDistance &&
                         withinContactDistance && separatingSpeedAllowed &&
                         candidateTargetReachable;

        UpdateContactState(ref state, foot, fallback, probePosition, hasGroundSample, sample,
            candidate, penetrationEmergency, allowGroundIK, targetOffset, deltaTime);

        // Body-height solving must use confirmed, anchored contacts, never swing-foot samples.
        if (state.phase == FootContactPhase.Stance && state.hasSupportTarget && state.ikBlend >= 0.5f)
        {
            latestBodyGroundTargetValid[index] = true;
            latestBodyGroundTargets[index] = GetSupportIKTargetPosition(state, footHeight);
        }

        Vector3 animationTargetPosition = fallback + targetOffset;
        Vector3 targetPosition = animationTargetPosition;
        Quaternion targetRotation = foot.Leg3Transform.rotation;
        bool keepSupportTarget = state.hasSupportTarget && state.phase == FootContactPhase.Stance;
        if (keepSupportTarget)
        {
            Vector3 supportNormal = GetSupportNormal(state);
            targetPosition = GetSupportIKTargetPosition(state, footHeight);
            state.supportCorrection = targetPosition - animationTargetPosition;

            if (IsTargetReachable(foot, targetPosition))
            {
                Quaternion groundRotation = Quaternion.FromToRotation(transform.up, supportNormal)
                                            * foot.Leg3Transform.rotation;
                targetRotation = Quaternion.Slerp(foot.Leg3Transform.rotation, groundRotation,
                    weight * state.ikBlend);
            }
            else
            {
                state.phase = FootContactPhase.Release;
                state.hasLiftedSinceRelease = false;
                state.lostGroundTime = contactLostGraceTime;
            }
        }

        float effectiveWeight = allowGroundIK ? weight * state.ikBlend : 0f;
        // During release, let the target follow the current animated pose while IK weight fades.
        // Keeping a world-anchored target during release drags the limb behind the moving body.
        Vector3 finalTargetPosition = keepSupportTarget ? targetPosition : animationTargetPosition;
        float targetWriteStep = state.hasPreviousTarget
            ? Vector3.Distance(state.previousTargetPosition, finalTargetPosition)
            : 0f;
        if (targetWriteStep >= state.maxTargetWriteStep)
        {
            state.maxTargetWriteStep = targetWriteStep;
            state.maxTargetWritePhase = state.phase;
        }
        TwoBoneIKConstraint ikConstraint = foot.IKConstraint;
        if (ikConstraint && Mathf.Abs(ikConstraint.weight - effectiveWeight) > 0.0001f)
            ikConstraint.weight = effectiveWeight;
        foot.SetGroundIKTargetPosition(finalTargetPosition);
        foot.IKTarget.rotation = targetRotation;

        if (debugOnFootIKTarget && Time.unscaledTime >= nextTargetDiagnosticTimes[index])
        {
            nextTargetDiagnosticTimes[index] = Time.unscaledTime + 0.5f;
            Vector3 supportDelta = keepSupportTarget ? probePosition - GetSupportPoint(state) : Vector3.zero;
            float supportDrift = keepSupportTarget
                ? Vector3.ProjectOnPlane(supportDelta, GetSupportNormal(state)).magnitude
                : 0f;
            Debug.Log($"[HorseGroundFootIK Sample:{name}] footIndex={index}, foot={foot.name}, " +
                      $"phase={state.phase}, candidate={candidate}, allowGroundIK={allowGroundIK}, " +
                      $"samples={(hasGroundSample ? sample.sampleCount : 0)}, " +
                      $"sampleMethod={(hasGroundSample ? (sample.usedSphereCast ? "sphere" : "ray") : "miss")}, " +
                      $"rayHits={sample.rayHitCount}, validRays={sample.validRayCount}, " +
                      $"sphereHit={sample.sphereHit}, sphereValid={sample.sphereValid}, " +
                      $"groundMask={groundMask.value}, rayStartHeight={rayStartHeight:F3}, rayLength={rayLength:F3}, " +
                      $"rayOrigin={(probePosition + GetCharacterUp() * rayStartHeight):F3}, " +
                      $"rayEnd={(probePosition + GetCharacterUp() * (rayStartHeight - rayLength)):F3}, " +
                      $"center={FormatHit(sample.hitCenter, sample.centerHit, sample.validCenter)}, " +
                      $"front={FormatHit(sample.hitFront, sample.frontHit, sample.validFront)}, " +
                      $"back={FormatHit(sample.hitBack, sample.backHit, sample.validBack)}, " +
                      $"sphere={FormatHit(sample.sphereHit, sample.sphereHitInfo, sample.sphereValid)}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"withinGroundDistance={withinGroundDistance}, " +
                      $"withinContactDistance={withinContactDistance}, " +
                      $"separatingSpeedLimit={separatingSpeedLimit:F3}, " +
                      $"separatingDistance={separatingDistance:F4}, " +
                      $"penetrationEmergency={penetrationEmergency}, " +
                      $"separatingSpeedAllowed={separatingSpeedAllowed}, " +
                      $"candidateTargetReachable={candidateTargetReachable}, " +
                      $"samplePoint={(hasGroundSample ? sample.point.ToString("F3") : "n/a")}, " +
                      $"sampleNormal={(hasGroundSample ? sample.normal.ToString("F3") : "n/a")}, " +
                      $"candidateCorrection={candidateCorrection:F3}, " +
                      $"separatingSpeed={separatingSpeed:F3}, blend={state.ikBlend:F2}, " +
                      $"poseVersion={poseVersion}, probeDeltaTime={probeSampleDeltaTime:F4}, " +
                      $"probe={probePosition:F3}, animLeg3={fallback:F3}, " +
                      $"supportPoint={(keepSupportTarget ? GetSupportPoint(state).ToString("F3") : "n/a")}, " +
                      $"supportDrift={supportDrift:F3}, " +
                      $"groundCorrection={(keepSupportTarget ? state.supportCorrection.ToString("F3") : "n/a")}, " +
                      $"offset={targetOffset:F3}, targetWriteStep={targetWriteStep:F4}, " +
                      $"maxTargetWriteStep={state.maxTargetWriteStep:F4}, " +
                      $"maxTargetWritePhase={state.maxTargetWritePhase}, " +
                      $"targetCommand={foot.AnimationJobIKTargetPosition:F3}, targetScene={foot.IKTarget.position:F3}, " +
                      $"target={finalTargetPosition:F3}, constraintFound={ikConstraint != null}, " +
                      $"constraintWeight={effectiveWeight:F2}", this);
            state.maxTargetWriteStep = 0f;
        }

        state.previousTargetPosition = finalTargetPosition;
        state.hasPreviousTarget = true;

        LogDiagnostic($"foot[{index}] reader={foot.name}, phase={state.phase}, " +
                      $"samples={(hasGroundSample ? sample.sampleCount : 0)}, " +
                      $"rayHit={hasGroundSample}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"separatingSpeed={separatingSpeed:F3}, blend={state.ikBlend:F2}, " +
                      $"target={finalTargetPosition:F3}, weight={effectiveWeight:F2}, " +
                      $"mask={groundMask.value}");
    }

    private void UpdateContactState(ref FootRuntimeState state, HorseFootPoseReader foot,
        Vector3 fallback, Vector3 probePosition, bool hasGroundSample, GroundSample sample,
        bool candidate, bool penetrationEmergency, bool allowGroundIK, Vector3 targetOffset,
        float deltaTime)
    {
        if (state.phase == FootContactPhase.Release && hasGroundSample &&
            sample.distance > Mathf.Max(singleRayContactDistance, footHeight))
        {
            state.hasLiftedSinceRelease = true;
        }

        if (!allowGroundIK)
        {
            state.phase = state.ikBlend > 0f ? FootContactPhase.Release : FootContactPhase.Swing;
            state.candidateTime = 0f;
            state.lostGroundTime = 0f;
            state.liftoffTime = 0f;
            ClearSupport(ref state);
        }
        else if (penetrationEmergency &&
                 (state.phase == FootContactPhase.Swing || state.phase == FootContactPhase.ContactCandidate))
        {
            SetSupport(ref state, sample, fallback, targetOffset, probePosition);
            state.phase = FootContactPhase.Stance;
            state.candidateTime = 0f;
            state.lostGroundTime = 0f;
            state.liftoffTime = 0f;
        }
        else
        {
            switch (state.phase)
            {
                case FootContactPhase.Swing:
                    if (candidate)
                    {
                        state.phase = FootContactPhase.ContactCandidate;
                        state.candidateTime = deltaTime;
                    }
                    break;

                case FootContactPhase.ContactCandidate:
                    if (!candidate)
                    {
                        state.phase = FootContactPhase.Swing;
                        state.candidateTime = 0f;
                    }
                    else
                    {
                        state.candidateTime += deltaTime;
                        if (state.candidateTime >= contactConfirmTime)
                        {
                            SetSupport(ref state, sample, fallback, targetOffset, probePosition);
                            state.phase = FootContactPhase.Stance;
                            state.lostGroundTime = 0f;
                            state.liftoffTime = 0f;
                        }
                    }
                    break;

                case FootContactPhase.Stance:
                {
                    Vector3 supportPoint = GetSupportPoint(state);
                    Vector3 supportNormal = GetSupportNormal(state);
                    Vector3 supportDelta = probePosition - supportPoint;
                    float distanceToSupport = Vector3.Dot(supportDelta, supportNormal);
                    float stanceDrift = Vector3.ProjectOnPlane(supportDelta, supportNormal).magnitude;
                    bool nearSurface = hasGroundSample &&
                                       sample.distance >= -maxGroundDistance &&
                                       sample.distance <= Mathf.Max(singleRayContactDistance, footHeight);
                    bool reachable = IsTargetReachable(foot, GetSupportIKTargetPosition(state, footHeight));

                    state.lostGroundTime = nearSurface && reachable
                        ? 0f
                        : state.lostGroundTime + deltaTime;
                    // Vertical animation velocity can spike while the sampled foot still penetrates the ground.
                    bool separating = distanceToSupport > groundExitDistance;
                    state.liftoffTime = separating ? state.liftoffTime + deltaTime : 0f;

                    if (state.lostGroundTime >= contactLostGraceTime ||
                        state.liftoffTime >= liftoffConfirmTime || !reachable)
                    {
                        state.phase = FootContactPhase.Release;
                        state.hasLiftedSinceRelease = false;
                    }
                    else if (stanceDrift > maxStanceDrift)
                    {
                        state.phase = FootContactPhase.Release;
                        state.hasLiftedSinceRelease = false;
                    }
                    break;
                }

                case FootContactPhase.Release:
                    if (state.ikBlend <= 0.001f && state.hasLiftedSinceRelease)
                    {
                        ClearSupport(ref state);
                        state.hasLiftedSinceRelease = false;
                        if (candidate)
                        {
                            state.phase = FootContactPhase.ContactCandidate;
                            state.candidateTime = deltaTime;
                        }
                        else
                        {
                            state.phase = FootContactPhase.Swing;
                        }
                    }
                    break;
            }
        }

        float targetBlend = state.phase == FootContactPhase.Stance ? 1f : 0f;
        state.ikBlend = Mathf.MoveTowards(state.ikBlend, targetBlend, ikBlendSpeed * deltaTime);
    }

    private bool TryGetGroundSample(Vector3 probePosition, out GroundSample sample)
    {
        sample = default;
        Vector3 up = GetCharacterUp();
        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.ProjectOnPlane(Vector3.forward, up);
        forward.Normalize();

        Vector3 origin = probePosition + up * rayStartHeight;
        Vector3 forwardOffset = forward * groundProbeHalfLength;
        bool hitCenter = Physics.Raycast(origin, -up, out RaycastHit centerHit,
            rayLength, groundMask, QueryTriggerInteraction.Ignore);
        bool hitFront = Physics.Raycast(origin + forwardOffset, -up, out RaycastHit frontHit,
            rayLength, groundMask, QueryTriggerInteraction.Ignore);
        bool hitBack = Physics.Raycast(origin - forwardOffset, -up, out RaycastHit backHit,
            rayLength, groundMask, QueryTriggerInteraction.Ignore);

        sample.hitCenter = hitCenter;
        sample.hitFront = hitFront;
        sample.hitBack = hitBack;
        sample.centerHit = centerHit;
        sample.frontHit = frontHit;
        sample.backHit = backHit;

        bool validCenter = hitCenter && IsValidGroundHit(centerHit, up);
        bool validFront = hitFront && IsValidGroundHit(frontHit, up);
        bool validBack = hitBack && IsValidGroundHit(backHit, up);
        sample.validCenter = validCenter;
        sample.validFront = validFront;
        sample.validBack = validBack;
        sample.rayHitCount = (hitCenter ? 1 : 0) + (hitFront ? 1 : 0) + (hitBack ? 1 : 0);
        sample.validRayCount = (validCenter ? 1 : 0) + (validFront ? 1 : 0) + (validBack ? 1 : 0);

        RaycastHit first = default;
        RaycastHit second = default;
        bool hasPair = false;
        bool bestPairHasCenter = false;
        float bestHeightSpread = float.PositiveInfinity;

        ConsiderPair(validCenter, centerHit, validFront, frontHit, up,
            true, ref first, ref second, ref hasPair, ref bestPairHasCenter, ref bestHeightSpread);
        ConsiderPair(validCenter, centerHit, validBack, backHit, up,
            true, ref first, ref second, ref hasPair, ref bestPairHasCenter, ref bestHeightSpread);
        ConsiderPair(validFront, frontHit, validBack, backHit, up,
            false, ref first, ref second, ref hasPair, ref bestPairHasCenter, ref bestHeightSpread);

        if (hasPair)
        {
            bool sameSupport = first.collider == second.collider;
            if (bestPairHasCenter)
            {
                sample.point = centerHit.point;
                sample.normal = centerHit.normal;
                sample.collider = centerHit.collider;
            }
            else if (sameSupport)
            {
                sample.point = (first.point + second.point) * 0.5f;
                sample.normal = (first.normal + second.normal).normalized;
                sample.collider = first.collider;
            }
            else
            {
                RaycastHit nearest = Vector3.Dot(probePosition - first.point, up) <=
                                     Vector3.Dot(probePosition - second.point, up) ? first : second;
                sample.point = nearest.point;
                sample.normal = nearest.normal;
                sample.collider = nearest.collider;
            }
            sample.sampleCount = 2;
            sample.distance = Vector3.Dot(probePosition - sample.point, up);
            return true;
        }

        float centerDistance = validCenter
            ? Vector3.Dot(probePosition - centerHit.point, up)
            : float.PositiveInfinity;
        if (validCenter && Mathf.Abs(centerDistance) <= Mathf.Max(singleRayContactDistance, maxGroundDistance))
        {
            sample.point = centerHit.point;
            sample.normal = centerHit.normal;
            sample.collider = centerHit.collider;
            sample.sampleCount = 1;
            sample.distance = centerDistance;
            return true;
        }

        bool hitSphere = Physics.SphereCast(origin, groundProbeRadius, -up, out RaycastHit sphereHit,
            rayLength, groundMask, QueryTriggerInteraction.Ignore);
        sample.sphereHit = hitSphere;
        sample.sphereHitInfo = sphereHit;
        sample.sphereValid = hitSphere && IsValidGroundHit(sphereHit, up);
        if (sample.sphereValid)
        {
            float sphereDistance = Vector3.Dot(probePosition - sphereHit.point, up);
            if (Mathf.Abs(sphereDistance) <= maxGroundDistance)
            {
                sample.point = sphereHit.point;
                sample.normal = sphereHit.normal;
                sample.collider = sphereHit.collider;
                sample.sampleCount = 1;
                sample.distance = sphereDistance;
                sample.usedSphereCast = true;
                return true;
            }
        }

        return false;
    }

    private void ConsiderPair(bool validA, RaycastHit hitA, bool validB, RaycastHit hitB,
        Vector3 up, bool containsCenter, ref RaycastHit bestA, ref RaycastHit bestB,
        ref bool hasPair, ref bool bestContainsCenter, ref float bestSpread)
    {
        if (!validA || !validB)
            return;

        float heightSpread = Mathf.Abs(Vector3.Dot(hitA.point - hitB.point, up));
        float normalDifference = Vector3.Angle(hitA.normal, hitB.normal);
        if (heightSpread > maxGroundSampleHeightDifference ||
            normalDifference > maxGroundSampleNormalAngle || heightSpread >= bestSpread)
            return;

        bestA = hitA;
        bestB = hitB;
        bestSpread = heightSpread;
        hasPair = true;
        bestContainsCenter = containsCenter;
    }

    private bool IsValidGroundHit(RaycastHit hit, Vector3 up)
    {
        if (!hit.collider || Vector3.Angle(hit.normal, up) > maxGroundSlopeAngle)
            return false;

        return !horse || (hit.collider.transform != horse.transform &&
                          !hit.collider.transform.IsChildOf(horse.transform));
    }

    private string FormatHit(bool hit, RaycastHit hitInfo, bool valid)
    {
        if (!hit)
            return "miss";

        Collider collider = hitInfo.collider;
        float normalAngle = Vector3.Angle(hitInfo.normal, transform.up);
        bool self = collider && horse && (collider.transform == horse.transform ||
                                          collider.transform.IsChildOf(horse.transform));
        string colliderName = collider ? collider.name : "<no collider>";
        return $"{colliderName},valid={valid},self={self}," +
               $"angle={normalAngle:F1},point={hitInfo.point:F3},normal={hitInfo.normal:F3}";
    }

    private bool IsTargetReachable(HorseFootPoseReader foot, Vector3 targetPosition)
    {
        Transform leg1 = foot.Leg1Transform;
        Transform leg2 = foot.Leg2Transform;
        Transform leg3 = foot.Leg3Transform;
        if (!leg1 || !leg2 || !leg3)
            return false;

        float upperLength = Vector3.Distance(leg1.position, leg2.position);
        float lowerLength = Vector3.Distance(leg2.position, leg3.position);
        if (upperLength <= 0.0001f || lowerLength <= 0.0001f)
            return true;

        float margin = Mathf.Min(legReachMargin, Mathf.Min(upperLength, lowerLength) * 0.5f);
        float distance = Vector3.Distance(leg1.position, targetPosition);
        float minReach = Mathf.Abs(upperLength - lowerLength) + margin;
        float maxReach = upperLength + lowerLength - margin;
        return distance >= minReach && distance <= maxReach;
    }

    private Vector3 GetGroundCorrection(Vector3 probePosition, GroundSample sample)
    {
        Vector3 correction = sample.point + sample.normal * footHeight - probePosition;
        return Vector3.ClampMagnitude(correction, maxGroundCorrectionDistance);
    }

    private void SetSupport(ref FootRuntimeState state, GroundSample sample, Vector3 fallback,
        Vector3 targetOffset, Vector3 probePosition)
    {
        state.supportWorldPoint = sample.point;
        state.supportWorldNormal = sample.normal;
        state.supportCorrection = GetGroundCorrection(probePosition, sample);
        Vector3 leg3ToFootOffset = fallback + targetOffset - probePosition;
        state.supportWorldTargetOffset = leg3ToFootOffset;
        state.hasSupportTarget = true;
        state.supportTransform = sample.collider ? sample.collider.transform : null;
        if (state.supportTransform)
        {
            state.supportLocalPoint = state.supportTransform.InverseTransformPoint(sample.point);
            state.supportLocalNormal = state.supportTransform.InverseTransformDirection(sample.normal).normalized;
            state.supportLocalTargetOffset = state.supportTransform.InverseTransformVector(leg3ToFootOffset);
        }
    }

    private static void ClearSupport(ref FootRuntimeState state)
    {
        state.supportTransform = null;
        state.hasSupportTarget = false;
    }

    private static Vector3 GetSupportPoint(FootRuntimeState state)
    {
        return state.supportTransform
            ? state.supportTransform.TransformPoint(state.supportLocalPoint)
            : state.supportWorldPoint;
    }

    private static Vector3 GetSupportNormal(FootRuntimeState state)
    {
        return state.supportTransform
            ? state.supportTransform.TransformDirection(state.supportLocalNormal).normalized
            : state.supportWorldNormal.sqrMagnitude > 0.0001f ? state.supportWorldNormal : Vector3.up;
    }

    private Vector3 GetSupportIKTargetPosition(FootRuntimeState state, float surfaceOffset)
    {
        Vector3 targetOffset = state.supportTransform
            ? state.supportTransform.TransformVector(state.supportLocalTargetOffset)
            : state.supportWorldTargetOffset;
        return GetSupportPoint(state) + GetSupportNormal(state) * surfaceOffset + targetOffset;
    }

    private void LogDiagnostic(string message)
    {
        if (!debugOnFootIK || Time.unscaledTime < nextDiagnosticTime) return;
        nextDiagnosticTime = Time.unscaledTime + 1f;
        Debug.Log($"[HorseGroundFootIK:{name}] enabled={enabled}, active={gameObject.activeInHierarchy}, {message}", this);
    }

    private void OnDrawGizmos()
    {
        if (!gizmosOnFootIK || feet == null) return;

        Vector3 up = GetCharacterUp();
        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
        Vector3 forwardOffset = forward * groundProbeHalfLength;

        foreach (HorseFootPoseReader foot in feet)
        {
            if (!foot || !foot.FootTransform) continue;

            Vector3 probePosition = Application.isPlaying && foot.HasSampledPose
                ? foot.SampledFootPosition
                : foot.FootTransform.position;
            Vector3 origin = probePosition + up * rayStartHeight;

            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(origin, origin - up * rayLength);
            Gizmos.color = Color.green;
            Gizmos.DrawWireSphere(origin, groundProbeRadius);
            Gizmos.DrawWireSphere(origin - up * rayLength, groundProbeRadius);
            Gizmos.DrawLine(origin + forwardOffset, origin + forwardOffset - up * rayLength);
            Gizmos.DrawLine(origin - forwardOffset, origin - forwardOffset - up * rayLength);
        }
    }
}
