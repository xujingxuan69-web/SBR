using UnityEngine;
using UnityEngine.Animations.Rigging;

[DefaultExecutionOrder(10000)]
public sealed class HorseGroundFootIK : MonoBehaviour
{
    public struct BodyHeightOffsetDiagnostics
    {
        public Vector4 footOffsets;
        public int validMask;
        public int pelvisSourceMask;
        public float maximumOffset;
        public float minimumOffset;
        public float lowerContribution;
        public float liftContribution;
        public float unclampedTarget;
        public float clampedTarget;
        public bool hasFootOffsets;
    }

    [SerializeField] private HorseFootPoseReader[] feet = new HorseFootPoseReader[4];
    [SerializeField] private Vector3[] ikTargetOffsets = new Vector3[4];
    [SerializeField, Tooltip("Fastest: one ray per foot. Simple: three-point ground plane. Best: one ray plus a predicted capsule cast.")]
    private GroundSampleQuality samplingQuality = GroundSampleQuality.Simple;
    [SerializeField] private LayerMask groundMask = 1 << 16;
    [SerializeField, Min(0.01f)] private float rayStartHeight = 0.5f;
    [SerializeField, Min(0.01f)] private float rayLength = 1.5f;
    [SerializeField, Min(0f)] private float groundProbeHalfLength = 0.08f;
    [SerializeField, Min(0.001f)] private float groundProbeRadius = 0.06f;
    [SerializeField, Min(0f)] private float groundProbePrediction = 0.05f;
    [SerializeField, Min(0f), Tooltip("Extra terrain look-ahead used only for body pitch estimation.")] private float bodyGroundLookAheadDistance = 0.4f;
    [SerializeField, Min(0f)] private float maxGroundSampleHeightDifference = 0.12f;
    [SerializeField, Range(0f, 90f)] private float maxGroundSampleNormalAngle = 20f;
    [SerializeField, Min(0.01f)] private float maxGroundDistance = 0.65f;
    [SerializeField, Min(0f)] private float groundCorrectionStartDistance = 0.08f;
    [SerializeField, Range(0f, 90f)] private float maxGroundSlopeAngle = 60f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum ground-normal tilt toward the horse's forward axis.")] private float maxFootPitchForward = 30f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum ground-normal tilt toward the horse's backward axis.")] private float maxFootPitchBackward = 30f;
    [SerializeField, Range(0f, 10f), Tooltip("Maximum ground-normal tilt toward either side of the horse.")] private float maxFootRoll = 10f;
    [SerializeField] private float footHeight = 0.02f;
    [SerializeField, Range(0f, 1f)] private float weight = 1f;
    [SerializeField, Range(0f, 1f)] private float footRotationWeight = 1f;
    [SerializeField, Min(0f), Tooltip("FinalIK-style response speed for ground height offsets.")] private float ikBlendSpeed = 2.5f;
    [SerializeField, Min(0f), Tooltip("FinalIK-style response speed for foot rotation.")] private float footRotationSpeed = 7f;
    [SerializeField, Min(0.01f)] private float maxGroundCorrectionDistance = 0.5f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum leg-root rotation toward the horse's forward direction when the target is unreachable.")]
    private float maxLegRootRotationForward = 20f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum leg-root rotation toward the horse's backward direction when the target is unreachable.")]
    private float maxLegRootRotationBackward = 20f;
    [SerializeField, Min(0f)] private float lowerBodyWeight = 1f;
    [SerializeField, Min(0f)] private float liftBodyWeight = 0.5f;
    [SerializeField] private bool debugOnPoseReader;
    [SerializeField] private bool debugOnFootIK;
    [SerializeField] private bool debugOnFootIKTarget;
    [SerializeField] private bool gizmosOnPoseReader = true;
    [SerializeField] private bool gizmosOnFootIK = true;

    private enum GroundSampleQuality
    {
        Fastest,
        Simple,
        Best
    }

    private struct FootRuntimeState
    {
        public bool hasPreviousProbe;
        public Vector3 previousProbePosition;
        public int previousProbeSampleVersion;
        public float previousProbeSampleTime;
        public Vector3 groundCorrection;
        public Quaternion groundRotationOffset;
        public bool hasGroundRotationOffset;
        public float ikWeight;
        public bool hasPreviousTarget;
        public Vector3 previousTargetPosition;
    }

    private struct GroundSample
    {
        public Vector3 point;
        public Vector3 normal;
        public float distance;
        public int sampleCount;
        public bool usedCapsuleCast;
        public int rayHitCount;
        public int validRayCount;
        public bool capsuleHit;
        public bool capsuleValid;
        public bool hitCenter;
        public bool hitFront;
        public bool hitSide;
        public bool validCenter;
        public bool validFront;
        public bool validSide;
        public Collider collider;
        public RaycastHit centerHit;
        public RaycastHit frontHit;
        public RaycastHit sideHit;
        public RaycastHit capsuleHitInfo;
    }

    public bool DebugOnPoseReader => debugOnPoseReader;
    public bool DebugOnFootIKTarget => debugOnFootIKTarget;
    public bool GizmosOnPoseReader => gizmosOnPoseReader;

    private Horse horse;
    private FootRuntimeState[] footStates;
    private float[] latestBodyFootOffsets;
    private bool[] latestBodyFootOffsetValid;
    private Vector3[] latestGroundSamplePoints;
    private bool[] latestGroundSampleValid;
    private float nextDiagnosticTime;
    private float[] nextTargetDiagnosticTimes;

    private void Awake()
    {
        horse = GetComponentInParent<Horse>();
        EnsureFootStates();
    }

    // The horse Animator uses AnimatePhysics; write each target before that fixed-step rig evaluation.
    private void FixedUpdate()
    {
        if (feet == null)
            return;

        EnsureFootStates();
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

            int poseVersion = foot.SampledPoseVersion;
            if (poseVersion >= 0 && poseVersion == footStates[i].previousProbeSampleVersion)
                continue;

            UpdateFoot(i, foot, ref footStates[i], allowGroundIK, Time.fixedDeltaTime);
        }
    }

    private void EnsureFootStates()
    {
        if (footStates == null || footStates.Length != feet.Length)
            footStates = new FootRuntimeState[feet.Length];
        if (latestBodyFootOffsets == null || latestBodyFootOffsets.Length != feet.Length)
        {
            latestBodyFootOffsets = new float[feet.Length];
            latestBodyFootOffsetValid = new bool[feet.Length];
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
            if (!latestGroundSampleValid[i])
                continue;
            Vector3 plantedPoint = latestGroundSamplePoints[i];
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
        bool lookAheadOnFront = !horse || horse.horizontalSpeed >= -0.1f;
        Vector3 travelDirection = forward * (lookAheadOnFront ? 1f : -1f);
        Vector3 frontCenter = frontPoints / frontCount;
        Vector3 rearCenter = rearPoints / rearCount;
        Vector3 lookAheadCenter = (lookAheadOnFront ? frontCenter : rearCenter) +
                                  travelDirection * bodyGroundLookAheadDistance;
        Vector3 lookAheadOrigin = lookAheadCenter + up * rayStartHeight;
        if (bodyGroundLookAheadDistance > 0f &&
            Physics.Raycast(lookAheadOrigin, -up, out RaycastHit lookAheadHit,
                rayLength, groundMask, QueryTriggerInteraction.Ignore) &&
            IsValidGroundHit(lookAheadHit, up))
        {
            if (lookAheadOnFront)
                frontCenter = lookAheadHit.point;
            else
                rearCenter = lookAheadHit.point;
        }

        Vector3 frontToRear = frontCenter - rearCenter;
        float run = Vector3.Dot(frontToRear, forward);
        if (Mathf.Abs(run) < 0.1f)
            return false;

        float rise = Vector3.Dot(frontToRear, up);
        slopeForward = (forward + up * (rise / run)).normalized;
        supportPoint = (frontCenter + rearCenter) * 0.5f;
        return true;
    }

    public bool TryGetBodyHeightOffset(float maxOffset, out float targetOffset)
    {
        return TryGetBodyHeightOffset(maxOffset, out targetOffset, out _);
    }

    public bool TryGetBodyHeightOffset(float maxOffset, out float targetOffset,
        out BodyHeightOffsetDiagnostics diagnostics)
    {
        targetOffset = 0f;
        diagnostics = default;
        if (footStates == null || latestBodyFootOffsets == null || footStates.Length == 0)
            return false;

        float lowestFootOffset = float.NegativeInfinity;
        float highestFootOffset = float.PositiveInfinity;
        bool hasFootOffset = false;
        for (int i = 0; i < latestBodyFootOffsets.Length; i++)
        {
            if (!latestBodyFootOffsetValid[i])
                continue;

            float offset = latestBodyFootOffsets[i];
            if (i < 4)
            {
                diagnostics.footOffsets[i] = offset;
                diagnostics.validMask |= 1 << i;
            }

            // GrounderQuadruped translates its pelvis from hind-leg grounding; forelegs
            // influence body pitch separately through TryGetBodyPelvisPitch.
            if (i < 2)
                continue;

            diagnostics.pelvisSourceMask |= 1 << i;
            lowestFootOffset = Mathf.Max(lowestFootOffset, offset);
            highestFootOffset = Mathf.Min(highestFootOffset, offset);
            hasFootOffset = true;
        }

        if (!hasFootOffset)
            return false;

        float lowerOffset = Mathf.Max(0f, lowestFootOffset) * lowerBodyWeight;
        float liftOffset = Mathf.Max(0f, -highestFootOffset) * liftBodyWeight;
        float unclampedTarget = -lowerOffset + liftOffset;
        targetOffset = Mathf.Clamp(unclampedTarget, -maxOffset, maxOffset);
        diagnostics.maximumOffset = lowestFootOffset;
        diagnostics.minimumOffset = highestFootOffset;
        diagnostics.lowerContribution = lowerOffset;
        diagnostics.liftContribution = liftOffset;
        diagnostics.unclampedTarget = unclampedTarget;
        diagnostics.clampedTarget = targetOffset;
        diagnostics.hasFootOffsets = true;
        return true;
    }

    public bool TryGetBodyPelvisPitch(out float targetPitch)
    {
        targetPitch = 0f;
        if (latestBodyFootOffsets == null || latestBodyFootOffsetValid == null ||
            latestGroundSamplePoints == null || latestGroundSampleValid == null)
            return false;

        float frontOffset = 0f;
        float rearOffset = 0f;
        Vector3 frontPoint = Vector3.zero;
        Vector3 rearPoint = Vector3.zero;
        int frontCount = 0;
        int rearCount = 0;
        for (int i = 0; i < latestBodyFootOffsets.Length; i++)
        {
            if (!latestBodyFootOffsetValid[i] || !latestGroundSampleValid[i])
                continue;

            if (i < 2)
            {
                frontOffset += latestBodyFootOffsets[i];
                frontPoint += latestGroundSamplePoints[i];
                frontCount++;
            }
            else if (i < 4)
            {
                rearOffset += latestBodyFootOffsets[i];
                rearPoint += latestGroundSamplePoints[i];
                rearCount++;
            }
        }

        if (frontCount == 0 || rearCount == 0)
            return false;

        frontOffset /= frontCount;
        rearOffset /= rearCount;
        frontPoint /= frontCount;
        rearPoint /= rearCount;
        Vector3 up = GetCharacterUp();
        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
        float foreAftDistance = Mathf.Abs(Vector3.Dot(frontPoint - rearPoint, forward));
        if (foreAftDistance < 0.1f)
            return false;

        targetPitch = Mathf.Atan2(frontOffset - rearOffset, foreAftDistance) * Mathf.Rad2Deg;
        return true;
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
        int poseVersion = foot.SampledPoseVersion;
        float sampleDeltaTime = poseVersion < 0 ? deltaTime :
            Mathf.Max(0f, foot.SampledPoseTime - state.previousProbeSampleTime);
        Vector3 probePrediction = Vector3.zero;
        float verticalProbeSpeed = 0f;
        if (state.hasPreviousProbe && sampleDeltaTime > 0f)
        {
            Vector3 probeVelocity = (probePosition - state.previousProbePosition) / sampleDeltaTime;
            verticalProbeSpeed = Vector3.Dot(probeVelocity, GetCharacterUp());
            probePrediction = Vector3.ClampMagnitude(
                Vector3.ProjectOnPlane(probeVelocity, GetCharacterUp()) * groundProbePrediction,
                groundProbeHalfLength);
        }

        bool hasGroundSample = TryGetGroundSample(probePosition, probePrediction, out GroundSample sample);
        state.previousProbePosition = probePosition;
        state.previousProbeSampleVersion = poseVersion;
        state.previousProbeSampleTime = poseVersion < 0 ? Time.time : foot.SampledPoseTime;
        state.hasPreviousProbe = true;

        Vector3 targetOffset = ikTargetOffsets != null && index < ikTargetOffsets.Length
            ? transform.TransformVector(ikTargetOffsets[index])
            : Vector3.zero;
        Vector3 up = GetCharacterUp();
        bool rootGrounded = horse && horse.kcc &&
                            (horse.kcc.GroundingStatus.FoundAnyGround || horse.HasGroundingGrace ||
                             horse.IsBlockedBySteepSlope);
        bool sampleUsable = hasGroundSample && Mathf.Abs(sample.distance) <= maxGroundDistance;
        bool useFallback = !sampleUsable && rootGrounded;
        float distanceWeight = sampleUsable
            ? 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(groundCorrectionStartDistance,
                maxGroundDistance,
                Mathf.Max(0f, sample.distance)))
            : 0f;
        latestGroundSampleValid[index] = sampleUsable;
        latestBodyFootOffsetValid[index] = false;
        if (sampleUsable)
        {
            latestGroundSamplePoints[index] = sample.point;
        }

        Vector3 correction = Vector3.zero;
        Quaternion animatedRotation = foot.HasSampledPose
            ? foot.SampledLeg3Rotation
            : foot.Leg3Transform.rotation;
        Quaternion desiredRotation = animatedRotation;
        float groundPitch = 0f;
        float groundRoll = 0f;
        bool applyGroundCorrection = allowGroundIK && rootGrounded && sampleUsable;
        if (applyGroundCorrection)
        {
            // Keep the animated foot's horizontal path; ground contact only changes height along character up.
            float heightError = Vector3.Dot(sample.point + up * footHeight - probePosition, up);
            correction = up * Mathf.Clamp(heightError, -maxGroundCorrectionDistance,
                maxGroundCorrectionDistance);
        }
        if (applyGroundCorrection && sampleUsable)
        {
            Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
            Vector3 right = Vector3.Cross(up, forward).normalized;
            groundPitch = Mathf.Atan2(Vector3.Dot(sample.normal, forward),
                Vector3.Dot(sample.normal, up)) * Mathf.Rad2Deg;
            groundRoll = -Mathf.Asin(Mathf.Clamp(Vector3.Dot(sample.normal, right), -1f, 1f)) *
                         Mathf.Rad2Deg;
            groundPitch = Mathf.Clamp(groundPitch, -maxFootPitchBackward, maxFootPitchForward);
            groundRoll = Mathf.Clamp(groundRoll, -maxFootRoll, maxFootRoll);
            Quaternion groundTilt = Quaternion.AngleAxis(groundPitch, right) *
                                    Quaternion.AngleAxis(groundRoll, forward);
            desiredRotation = groundTilt * animatedRotation;
        }

        float correctionAlpha = ikBlendSpeed <= 0f ? 1f : ikBlendSpeed * sampleDeltaTime;
        state.groundCorrection = Vector3.Lerp(state.groundCorrection, correction, correctionAlpha);
        latestBodyFootOffsetValid[index] = sampleUsable && rootGrounded && allowGroundIK;
        if (latestBodyFootOffsetValid[index])
            latestBodyFootOffsets[index] = -Vector3.Dot(state.groundCorrection, up);
        if (!state.hasGroundRotationOffset)
        {
            state.groundRotationOffset = Quaternion.identity;
            state.hasGroundRotationOffset = true;
        }
        float rotationAlpha = footRotationSpeed <= 0f ? 1f : footRotationSpeed * sampleDeltaTime;
        state.groundRotationOffset = Quaternion.Slerp(state.groundRotationOffset,
            Quaternion.Inverse(animatedRotation) * desiredRotation, rotationAlpha);
        Quaternion targetRotation = animatedRotation * Quaternion.Slerp(Quaternion.identity,
            state.groundRotationOffset, footRotationWeight);
        Vector3 leg3ToFootLocal = Quaternion.Inverse(animatedRotation) * (probePosition - fallback);
        Vector3 finalFootPosition = probePosition + targetOffset + state.groundCorrection;
        Vector3 finalTargetPosition = finalFootPosition - targetRotation * leg3ToFootLocal;
        float proximityWeight = distanceWeight;
        float targetIKWeight = allowGroundIK
            ? weight * proximityWeight * (rootGrounded ? 1f : 0f)
            : 0f;
        TwoBoneIKConstraint ikConstraint = foot.IKConstraint;
        state.ikWeight = targetIKWeight;
        float effectiveWeight = state.ikWeight;
        Quaternion legRootRotationOffset = Quaternion.identity;
        float legRootRotationAngle = 0f;
        float targetReachDistance = float.NaN;
        float maximumLegReach = float.NaN;
        float legReachExcess = 0f;
        if (applyGroundCorrection && effectiveWeight > 0f &&
            foot.Leg1Transform && foot.Leg2Transform && foot.Leg3Transform)
        {
            float upperLength = Vector3.Distance(foot.Leg1Transform.position, foot.Leg2Transform.position);
            float lowerLength = Vector3.Distance(foot.Leg2Transform.position, foot.Leg3Transform.position);
            maximumLegReach = upperLength + lowerLength - 0.02f;
            Vector3 targetDelta = finalTargetPosition - foot.SampledLeg1Position;
            targetReachDistance = targetDelta.magnitude;
            legReachExcess = Mathf.Max(0f, targetReachDistance - maximumLegReach);
            if (legReachExcess > 0f && targetDelta.sqrMagnitude > 0.000001f)
            {
                Vector3 animatedUpperLeg = foot.SampledLeg2Position - foot.SampledLeg1Position;

                if (animatedUpperLeg.sqrMagnitude > 0.000001f)
                {
                    Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
                    Vector3 right = Vector3.Cross(up, forward).normalized;
                    Vector3 upperPitch = Vector3.ProjectOnPlane(animatedUpperLeg, right);
                    Vector3 targetPitch = Vector3.ProjectOnPlane(targetDelta, right);
                    float requestedAngle = Mathf.Atan2(legReachExcess, Mathf.Max(lowerLength, 0.01f)) * Mathf.Rad2Deg;
                    if (upperPitch.sqrMagnitude > 0.000001f && targetPitch.sqrMagnitude > 0.000001f)
                    {
                        float direction = Vector3.SignedAngle(upperPitch, targetPitch, right);
                        float directionalLimit = direction < 0f
                            ? maxLegRootRotationForward
                            : maxLegRootRotationBackward;
                        legRootRotationAngle = Mathf.Sign(direction) * Mathf.Min(requestedAngle, directionalLimit);
                        legRootRotationOffset = Quaternion.AngleAxis(legRootRotationAngle, right);
                    }
                }
            }
        }
        float targetWriteStep = state.hasPreviousTarget
            ? Vector3.Distance(state.previousTargetPosition, finalTargetPosition)
            : 0f;
        if (ikConstraint && Mathf.Abs(ikConstraint.weight - effectiveWeight) > 0.0001f)
            ikConstraint.weight = effectiveWeight;
        foot.SetGroundLegRootRotationOffset(legRootRotationOffset);
        foot.SetGroundIKTargetPosition(finalTargetPosition);
        foot.SetGroundIKTargetRotation(targetRotation);

        if (debugOnFootIKTarget && Time.unscaledTime >= nextTargetDiagnosticTimes[index])
        {
            nextTargetDiagnosticTimes[index] = Time.unscaledTime + 0.5f;
            string sampleMethod = useFallback ? "fallback" :
                hasGroundSample ? (sample.usedCapsuleCast ? "capsule" : "ray") : "miss";
            Debug.Log($"[HorseGroundFootIK Sample:{name}] footIndex={index}, foot={foot.name}, " +
                      $"allowGroundIK={allowGroundIK}, " +
                      $"samples={(hasGroundSample ? sample.sampleCount : 0)}, " +
                      $"samplingQuality={samplingQuality}, " +
                      $"sampleMethod={sampleMethod}, " +
                      $"rayHits={sample.rayHitCount}, validRays={sample.validRayCount}, " +
                      $"capsuleHit={sample.capsuleHit}, capsuleValid={sample.capsuleValid}, " +
                      $"groundMask={groundMask.value}, rayStartHeight={rayStartHeight:F3}, rayLength={rayLength:F3}, " +
                      $"probePrediction={probePrediction:F3}, " +
                      $"rayOrigin={(probePosition + GetCharacterUp() * rayStartHeight + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"rayEnd={(probePosition + GetCharacterUp() * (rayStartHeight - rayLength) + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"center={FormatHit(sample.hitCenter, sample.centerHit, sample.validCenter)}, " +
                      $"front={FormatHit(sample.hitFront, sample.frontHit, sample.validFront)}, " +
                      $"side={FormatHit(sample.hitSide, sample.sideHit, sample.validSide)}, " +
                      $"capsule={FormatHit(sample.capsuleHit, sample.capsuleHitInfo, sample.capsuleValid)}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"sampleUsable={sampleUsable}, rootGrounded={rootGrounded}, fallback={useFallback}, " +
                      $"correctionActive={applyGroundCorrection}, " +
                      $"requestedCorrection={correction:F3}, " +
                      $"correctionAlpha={correctionAlpha:F3}, " +
                      $"correctionGap={(correction - state.groundCorrection):F3}, " +
                      $"verticalSpeed={verticalProbeSpeed:F3}, " +
                      $"limitedFootPitch={groundPitch:F1}, limitedFootRoll={groundRoll:F1}, " +
                      $"distanceWeight={distanceWeight:F2}, maxCorrection={maxGroundCorrectionDistance:F3}, " +
                      $"proximityWeight={proximityWeight:F2}, " +
                      $"targetReach={targetReachDistance:F3}/{maximumLegReach:F3}, " +
                      $"reachExcess={legReachExcess:F3}, " +
                      $"legRootRotation={legRootRotationAngle:F1}deg, " +
                      $"samplePoint={(hasGroundSample ? sample.point.ToString("F3") : "n/a")}, " +
                      $"sampleNormal={(hasGroundSample ? sample.normal.ToString("F3") : "n/a")}, " +
                      $"appliedCorrection={state.groundCorrection:F3}, " +
                      "supportLocked=False, " +
                      $"poseVersion={poseVersion}, probeDeltaTime={sampleDeltaTime:F4}, " +
                      $"probe={probePosition:F3}, animLeg3={fallback:F3}, " +
                      $"groundCorrection={state.groundCorrection:F3}, " +
                      "supportPoint=n/a, supportDrift=0.000, " +
                      $"offset={targetOffset:F3}, targetWriteStep={targetWriteStep:F4}, " +
                      $"targetCommand={foot.AnimationJobIKTargetPosition:F3}, targetScene={foot.IKTarget.position:F3}, " +
                      $"target={finalTargetPosition:F3}, constraintFound={ikConstraint != null}, " +
                      $"constraintWeight={effectiveWeight:F2}", this);
        }

        state.previousTargetPosition = finalTargetPosition;
        state.hasPreviousTarget = true;

        LogDiagnostic($"foot[{index}] reader={foot.name}, " +
                      $"samples={(hasGroundSample ? sample.sampleCount : 0)}, " +
                      $"rayHit={hasGroundSample}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"target={finalTargetPosition:F3}, weight={effectiveWeight:F2}, " +
                      $"mask={groundMask.value}");
    }

    private bool TryGetGroundSample(Vector3 probePosition, Vector3 prediction, out GroundSample sample)
    {
        sample = default;
        Vector3 up = GetCharacterUp();
        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.ProjectOnPlane(Vector3.forward, up);
        forward.Normalize();
        Vector3 right = Vector3.ProjectOnPlane(horse ? horse.transform.right : transform.right, up).normalized;
        if (right.sqrMagnitude < 0.0001f)
            right = Vector3.Cross(up, forward).normalized;

        Vector3 origin = probePosition + up * rayStartHeight;
        Vector3 centerOrigin = origin +
                               (samplingQuality == GroundSampleQuality.Fastest ? prediction : Vector3.zero);
        sample.hitCenter = Physics.Raycast(centerOrigin, -up, out sample.centerHit,
            rayLength, groundMask, QueryTriggerInteraction.Ignore);
        sample.validCenter = sample.hitCenter && IsValidGroundHit(sample.centerHit, up);
        sample.rayHitCount = sample.hitCenter ? 1 : 0;
        sample.validRayCount = sample.validCenter ? 1 : 0;

        if (samplingQuality == GroundSampleQuality.Fastest)
        {
            if (sample.validCenter)
                SetSampleFromHit(ref sample, sample.centerHit, probePosition, up, 1);
            return sample.validCenter;
        }

        if (samplingQuality == GroundSampleQuality.Simple)
        {
            sample.hitFront = Physics.Raycast(origin + forward * groundProbeHalfLength + prediction, -up,
                out sample.frontHit, rayLength, groundMask, QueryTriggerInteraction.Ignore);
            sample.hitSide = Physics.Raycast(origin + right * (groundProbeRadius * 0.5f), -up,
                out sample.sideHit, rayLength, groundMask, QueryTriggerInteraction.Ignore);
            sample.validFront = sample.hitFront && IsValidGroundHit(sample.frontHit, up);
            sample.validSide = sample.hitSide && IsValidGroundHit(sample.sideHit, up);
            sample.rayHitCount += (sample.hitFront ? 1 : 0) + (sample.hitSide ? 1 : 0);
            sample.validRayCount += (sample.validFront ? 1 : 0) + (sample.validSide ? 1 : 0);

            if (sample.validCenter && sample.validFront && sample.validSide &&
                IsConsistentGroundTriangle(sample.centerHit, sample.frontHit, sample.sideHit,
                    up, out Vector3 planeNormal))
            {
                sample.point = sample.centerHit.point;
                sample.normal = planeNormal;
                sample.collider = sample.centerHit.collider;
                sample.sampleCount = 3;
                sample.distance = Vector3.Dot(probePosition - sample.point, up);
                return true;
            }

            if (sample.validCenter)
            {
                SetSampleFromHit(ref sample, sample.centerHit, probePosition, up, 1);
                return true;
            }

            RaycastHit fallbackHit = default;
            bool hasFallback = false;
            float fallbackDistance = float.PositiveInfinity;
            ConsiderRayFallback(sample.validFront, sample.frontHit, probePosition, up,
                ref fallbackHit, ref hasFallback, ref fallbackDistance);
            ConsiderRayFallback(sample.validSide, sample.sideHit, probePosition, up,
                ref fallbackHit, ref hasFallback, ref fallbackDistance);
            if (hasFallback)
                SetSampleFromHit(ref sample, fallbackHit, probePosition, up, 1);
            return hasFallback;
        }

        Vector3 capsuleStart = origin + forward * groundProbeHalfLength;
        Vector3 capsuleEnd = capsuleStart + prediction;
        sample.capsuleHit = Physics.CapsuleCast(capsuleStart, capsuleEnd, groundProbeRadius,
            -up, out sample.capsuleHitInfo, rayLength, groundMask, QueryTriggerInteraction.Ignore);
        sample.capsuleValid = sample.capsuleHit && IsValidGroundHit(sample.capsuleHitInfo, up);
        if (sample.capsuleValid)
        {
            float capsuleDistance = Vector3.Dot(probePosition - sample.capsuleHitInfo.point, up);
            if (Mathf.Abs(capsuleDistance) <= maxGroundDistance || !sample.validCenter)
            {
                SetSampleFromHit(ref sample, sample.capsuleHitInfo, probePosition, up, 1, true);
                return true;
            }
        }

        if (sample.validCenter)
        {
            SetSampleFromHit(ref sample, sample.centerHit, probePosition, up, 1);
            return true;
        }

        if (sample.capsuleValid)
        {
            SetSampleFromHit(ref sample, sample.capsuleHitInfo, probePosition, up, 1, true);
            return true;
        }

        return false;
    }

    private bool IsConsistentGroundTriangle(RaycastHit center, RaycastHit front, RaycastHit side,
        Vector3 up, out Vector3 normal)
    {
        normal = Vector3.Cross(front.point - center.point, side.point - center.point).normalized;
        if (Vector3.Dot(normal, up) < 0f)
            normal = -normal;
        if (normal.sqrMagnitude < 0.0001f || Vector3.Angle(normal, up) > maxGroundSlopeAngle)
            return false;

        float centerFrontHeight = Mathf.Abs(Vector3.Dot(center.point - front.point, up));
        float centerSideHeight = Mathf.Abs(Vector3.Dot(center.point - side.point, up));
        float frontSideHeight = Mathf.Abs(Vector3.Dot(front.point - side.point, up));
        if (Mathf.Max(centerFrontHeight, Mathf.Max(centerSideHeight, frontSideHeight)) >
            maxGroundSampleHeightDifference)
            return false;

        return Vector3.Angle(center.normal, front.normal) <= maxGroundSampleNormalAngle &&
               Vector3.Angle(center.normal, side.normal) <= maxGroundSampleNormalAngle &&
               Vector3.Angle(front.normal, side.normal) <= maxGroundSampleNormalAngle;
    }

    private static void ConsiderRayFallback(bool valid, RaycastHit hit, Vector3 probePosition,
        Vector3 up, ref RaycastHit bestHit, ref bool hasBest, ref float bestDistance)
    {
        if (!valid)
            return;

        float distance = Mathf.Abs(Vector3.Dot(probePosition - hit.point, up));
        if (distance >= bestDistance)
            return;

        bestHit = hit;
        bestDistance = distance;
        hasBest = true;
    }

    private static void SetSampleFromHit(ref GroundSample sample, RaycastHit hit,
        Vector3 probePosition, Vector3 up, int sampleCount, bool usedCapsuleCast = false)
    {
        sample.point = hit.point;
        sample.normal = hit.normal;
        sample.collider = hit.collider;
        sample.sampleCount = sampleCount;
        sample.distance = Vector3.Dot(probePosition - hit.point, up);
        sample.usedCapsuleCast = usedCapsuleCast;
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
        Vector3 right = Vector3.ProjectOnPlane(horse ? horse.transform.right : transform.right, up).normalized;
        Vector3 sideOffset = right * (groundProbeRadius * 0.5f);

        foreach (HorseFootPoseReader foot in feet)
        {
            if (!foot || !foot.FootTransform) continue;

            Vector3 probePosition = Application.isPlaying && foot.HasSampledPose
                ? foot.SampledFootPosition
                : foot.FootTransform.position;
            Vector3 origin = probePosition + up * rayStartHeight;

            Gizmos.color = Color.yellow;
            Gizmos.DrawLine(origin, origin - up * rayLength);
            if (samplingQuality == GroundSampleQuality.Simple)
            {
                Gizmos.DrawLine(origin + forwardOffset, origin + forwardOffset - up * rayLength);
                Gizmos.DrawLine(origin + sideOffset, origin + sideOffset - up * rayLength);
            }
            else if (samplingQuality == GroundSampleQuality.Best)
            {
                Vector3 capsuleOrigin = origin + forwardOffset;
                Gizmos.color = Color.green;
                Gizmos.DrawWireSphere(capsuleOrigin, groundProbeRadius);
                Gizmos.DrawWireSphere(capsuleOrigin - up * rayLength, groundProbeRadius);
                Gizmos.DrawLine(capsuleOrigin, capsuleOrigin - up * rayLength);
            }
        }
    }
}
