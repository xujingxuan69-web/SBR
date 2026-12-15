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
    [SerializeField, Range(0f, 90f)] private float maxGroundSlopeAngle = 60f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum ground-normal tilt toward the horse's forward axis.")] private float maxFootPitchForward = 30f;
    [SerializeField, Range(0f, 60f), Tooltip("Maximum ground-normal tilt toward the horse's backward axis.")] private float maxFootPitchBackward = 30f;
    [SerializeField, Range(0f, 10f), Tooltip("Maximum ground-normal tilt toward either side of the horse.")] private float maxFootRoll = 10f;
    [SerializeField] private float footHeight = 0.02f;
    [SerializeField, Tooltip("FinalIK foreleg Grounding height offset relative to the Animator root.")] private float forelegGroundingHeightOffset;
    [SerializeField, Tooltip("FinalIK hind-leg Grounding height offset relative to the Animator root.")] private float hindLegGroundingHeightOffset;
    [SerializeField, Range(0f, 1f)] private float weight = 1f;
    [SerializeField, Range(0f, 1f)] private float footRotationWeight = 1f;
    [SerializeField, Min(0f), Tooltip("FinalIK-style response speed for ground height offsets.")] private float ikBlendSpeed = 2.5f;
    [SerializeField, Min(0f), Tooltip("FinalIK-style response speed for foot rotation.")] private float footRotationSpeed = 7f;
    [SerializeField, Min(0.01f)] private float maxGroundCorrectionDistance = 0.5f;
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
    private Transform animatorRoot;
    private Transform groundingBaseRoot;
    private Transform forefeetGroundingRoot;
    private FootRuntimeState[] footStates;
    private const float HindClearance = 0.06f;
    private struct TurnFoot
    {
        public Vector3 point, landing;
        public float drift, lift;
        public float elapsed, duration, yawRate;
        public bool swinging;
    }

    private readonly TurnFoot[] turnFeet = new TurnFoot[4];
    private float turnWeight;
    private int turnDirection;
    private bool leadPending;
    private bool settlingTurn;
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
        if (feet.Length > 0 && feet[0])
        {
            animatorRoot = feet[0].AnimationRoot;
            groundingBaseRoot = animatorRoot;
            if (groundingBaseRoot)
            {
                GameObject rootObject = new GameObject("Horse Forefeet Grounding Root");
                forefeetGroundingRoot = rootObject.transform;
                forefeetGroundingRoot.SetParent(groundingBaseRoot, false);
            }
        }
    }

    private void OnDestroy()
    {
        if (forefeetGroundingRoot)
            Destroy(forefeetGroundingRoot.gameObject);
    }

    // The horse Animator uses AnimatePhysics; write each target before that fixed-step rig evaluation.
    private void FixedUpdate()
    {
        if (feet == null)
            return;

        EnsureFootStates();
        bool allowGroundIK = !IsInAirState();
        UpdateForefeetGroundingRoot();
        bool advancedTurn = false;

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

            if (!advancedTurn)
            {
                AdvanceTurn(allowGroundIK, Time.fixedDeltaTime);
                advancedTurn = true;
            }
            UpdateFoot(i, foot, ref footStates[i], allowGroundIK, Time.fixedDeltaTime);
        }
    }

    private void AdvanceTurn(bool allowGroundIK, float dt)
    {
        if (!allowGroundIK || !horse || !horse.IsStableGrounded || feet.Length < 4)
        {
            turnWeight = 0f;
            settlingTurn = false;
            return;
        }

        Vector3 up = GetCharacterUp();
        float speed = Mathf.Abs(horse.horizontalSpeed);
        bool turning = speed < 0.5f && Mathf.Abs(horse.TurnYawRate) > 0.01f;
        if (turnWeight == 0f)
        {
            if (!turning) return;
            for (int i = 0; i < 4; i++)
            {
                if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform) return;
                turnFeet[i] = new TurnFoot { point = feet[i].SampledFootPosition };
            }
            turnWeight = 1f;
            turnDirection = 0;
        }

        // Finish a stationary turn with recovery steps. Fade only when travelling.
        bool release = !turning && (horse.IsMoving || turnWeight < 1f);
        if (release || turnWeight < 1f)
        {
            turnWeight = horse.TurnStepExitTime > 0f
                ? Mathf.MoveTowards(turnWeight, release ? 0f : 1f, dt / horse.TurnStepExitTime)
                : (release ? 0f : 1f);
            if (turnWeight == 0f) return;
        }

        int direction = turning ? (horse.TurnYawRate > 0f ? 1 : -1) : 0;
        if (direction != turnDirection)
        {
            turnDirection = direction;
            leadPending = turning;
        }
        // Positive Unity yaw turns right. The first front step opens space for the other side.
        int insideFront = direction > 0 ? 1 : 0;
        float limit = Mathf.Max(0.01f, horse.TurnStepMaxDrift);
        float frontLimit = Mathf.Min(limit, 0.30f);
        float frontTrigger = Mathf.Clamp(horse.FrontStepTrigger, 0.01f, frontLimit);
        float hindTrigger = Mathf.Clamp(horse.HindStepTrigger, 0.01f, limit);
        if (turning || release) settlingTurn = turning;
        Vector3 center = horse.transform.position;
        bool anySwing = false;
        // Advance every hoof before testing either side's support distance.
        for (int i = 0; i < 4; i++)
        {
            if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform)
            {
                turnWeight = 0f;
                return;
            }
            ref TurnFoot foot = ref turnFeet[i];
            Vector3 ideal = feet[i].SampledFootPosition;
            if (foot.swinging)
            {
                bool front = i < 2;
                float previous = StepProgress(foot.elapsed / foot.duration, front);
                foot.elapsed = Mathf.Min(foot.duration, foot.elapsed + dt);
                float t = Mathf.Clamp01(foot.elapsed / foot.duration);
                float progress = StepProgress(t, front);
                float remainingBlend = t >= 1f ? 1f : (progress - previous) / Mathf.Max(0.00001f, 1f - previous);
                // Retarget from the current point if the predicted turn ends or reverses.
                if (t < 0.8f && (!turning || horse.TurnYawRate * foot.yawRate < 0f))
                    foot.landing = ideal;
                foot.point = front
                    ? FrontStepArc(foot.point, foot.landing, center, up, remainingBlend)
                    : Vector3.Lerp(foot.point, foot.landing, remainingBlend);
                float lift = front
                    ? Mathf.SmoothStep(0f, 1f, t < 0.45f ? t / 0.45f : (1f - t) / 0.55f)
                    : Mathf.Sin(Mathf.PI * t);
                foot.lift = t >= 1f ? 0f : horse.TurnStepHeight * lift;
                foot.swinging = t < 1f;
            }

            foot.drift = Vector3.ProjectOnPlane(foot.point - ideal, up).magnitude;
            anySwing |= foot.swinging;
        }
        if (release) return;

        int insideHind = insideFront + 2;
        int outsideHind = 5 - insideHind;
        float hindDuration = Mathf.Max(0.04f, horse.HindStepDuration);
        bool leadFront = turning && NeedsLeadStep(1 - insideFront, frontTrigger, horse.LeadStepDuration, center, up);
        bool leadHind = turning && turnFeet[outsideHind].drift >= hindTrigger * 0.5f &&
            NeedsLeadStep(outsideHind, hindTrigger, hindDuration, center, up);

        // A planted outside hind hoof approaches the midline as the rump sweeps around the KCC.
        // Give it priority if there is no longer enough room for a complete inside step.
        Vector3 right = horse.transform.right;
        Vector3 futureRight = Quaternion.AngleAxis(horse.TurnYawRate * hindDuration, up) * right;
        float outsideRoom = HindSideDistance(outsideHind, center, right);
        float futureRoom = HindSideDistance(outsideHind, center, futureRight);
        bool outsideFirst = turning && !turnFeet[outsideHind].swinging &&
            (outsideRoom <= HindClearance || futureRoom <= HindClearance ||
             turnFeet[outsideHind].drift >= hindTrigger);
        for (int slot = 0; slot < 4; slot++)
        {
            int i = slot;
            if (slot >= 2)
            {
                int first = turning ? (outsideFirst ? outsideHind : insideHind)
                                    : (turnFeet[2].drift >= turnFeet[3].drift ? 2 : 3);
                i = slot == 2 ? first : 5 - first;
            }
            ref TurnFoot foot = ref turnFeet[i];
            if (foot.swinging) continue;

            bool due;
            if (!turning)
            {
                float trigger = i < 2 ? frontTrigger : hindTrigger;
                due = settlingTurn && foot.drift >= Mathf.Min(0.075f, trigger);
            }
            else
            {
                Vector3 ideal = feet[i].SampledFootPosition;
                bool ahead = Vector3.Dot(foot.point - ideal, Vector3.Cross(up, ideal - center)) * horse.TurnYawRate > 0f;
                if (i < 2)
                {
                    // An advance landing can be a full reserve ahead without exhausting support.
                    due = !ahead && foot.drift >= frontLimit;
                    if (i == insideFront)
                        due |= leadPending || (leadFront && !ahead);
                }
                else
                {
                    due = !ahead && (foot.drift >= hindTrigger || (i == insideHind && !outsideFirst && leadHind));
                    due |= HindSideDistance(i, center, right) <= HindClearance;
                    if (i == outsideHind && outsideFirst && !ahead)
                        due |= futureRoom <= HindClearance && turnFeet[insideHind].drift >= hindTrigger;
                }
            }
            if (!due) continue;
            if (i >= 2 && turnFeet[5 - i].swinging && foot.drift < limit &&
                HindSideDistance(i, center, right) > 0f) continue;

            BeginTurnStep(i, direction, up, center, limit);
            anySwing = true;
            if (i == insideFront) leadPending = false;
        }

        if (!turning && !anySwing)
        {
            settlingTurn = false;
            turnWeight = Mathf.MoveTowards(turnWeight, 0f, dt / Mathf.Max(dt, horse.TurnStepExitTime));
        }
    }

    private static float StepProgress(float t, bool front)
    {
        // Quintic easing leaves more of the first and last quarter for lift and touchdown.
        return front ? t * t * t * (10f + t * (6f * t - 15f)) : Mathf.SmoothStep(0f, 1f, t);
    }

    private static Vector3 FrontStepArc(Vector3 from, Vector3 to, Vector3 center, Vector3 up, float blend)
    {
        if (blend >= 1f) return to;
        Vector3 start = Vector3.ProjectOnPlane(from - center, up);
        Vector3 end = Vector3.ProjectOnPlane(to - center, up);
        if (start.sqrMagnitude < 1e-6f || end.sqrMagnitude < 1e-6f)
            return Vector3.Lerp(from, to, blend);
        float angle = Vector3.SignedAngle(start, end, up);
        float radius = Mathf.Lerp(start.magnitude, end.magnitude, blend);
        Vector3 height = Vector3.Project(Vector3.Lerp(from, to, blend) - center, up);
        return center + height + Quaternion.AngleAxis(angle * blend, up) * (start.normalized * radius);
    }

    private float FrontLandingReserve(int index, Vector3 direction, Vector3 up, float reserve)
    {
        // Undo the predicted yaw on the tangent so the reach test uses the sampled pose.
        HorseFootPoseReader reader = feet[index];
        Vector3 root = reader.SampledLeg1Position;
        Vector3 mid = reader.SampledLeg2Position;
        Vector3 tip = reader.SampledLeg3Position;
        float reach = Vector3.Distance(root, mid) + Vector3.Distance(mid, tip) - HorseFootTarget.ReachMargin;
        if (reach <= 0f || direction.sqrMagnitude < 1e-6f) return 0f;

        ref FootRuntimeState state = ref footStates[index];
        Vector3 offset = state.groundCorrection;
        if (ikTargetOffsets != null && index < ikTargetOffsets.Length)
            offset += transform.TransformVector(ikTargetOffsets[index]);
        Vector3 baseReach = tip - root + Vector3.Project(offset, up);
        if (state.hasGroundRotationOffset)
        {
            Vector3 lever = reader.SampledFootPosition - tip;
            Quaternion tilt = Quaternion.Slerp(Quaternion.identity, state.groundRotationOffset, footRotationWeight);
            baseReach += lever - tilt * lever;
        }
        float along = Vector3.Dot(baseReach, direction);
        float remaining = reach * reach - baseReach.sqrMagnitude + along * along;
        return remaining <= 0f ? 0f : Mathf.Clamp(Mathf.Sqrt(remaining) - along, 0f, reserve);
    }

    private float HindSideDistance(int index, Vector3 center, Vector3 right)
    {
        return Vector3.Dot(turnFeet[index].point - center, right) * (index == 2 ? -1f : 1f);
    }

    private bool NeedsLeadStep(int outsideIndex, float trigger, float duration, Vector3 center, Vector3 up)
    {
        ref TurnFoot outside = ref turnFeet[outsideIndex];
        if (outside.swinging || outside.drift <= 0f) return false;
        Vector3 radius = Vector3.ProjectOnPlane(feet[outsideIndex].SampledFootPosition - center, up);
        if (Vector3.Dot(outside.point - center, Vector3.Cross(up, radius)) * horse.TurnYawRate > 0f)
            return false;
        float yaw = horse.TurnYawRate * Mathf.Max(0.04f, duration);
        Vector3 predicted = center + Quaternion.AngleAxis(yaw, up) * radius;
        float futureDrift = Vector3.ProjectOnPlane(outside.point - predicted, up).magnitude;
        return futureDrift >= trigger && futureDrift > outside.drift;
    }

    private void BeginTurnStep(int leader, int direction, Vector3 up, Vector3 center, float limit)
    {
        ref TurnFoot moving = ref turnFeet[leader];
        bool turning = direction != 0;
        int insideFront = direction > 0 ? 1 : 0;
        moving.elapsed = 0f;
        moving.yawRate = horse.TurnYawRate;
        moving.duration = Mathf.Max(0.04f, leader >= 2 ? horse.HindStepDuration :
            turning && leader == insideFront ? horse.LeadStepDuration : horse.TurnStepDuration);
        moving.landing = feet[leader].SampledFootPosition;
        if (turning)
        {
            Vector3 radius = Vector3.ProjectOnPlane(moving.landing - center, up);
            Quaternion yaw = Quaternion.AngleAxis(moving.yawRate * moving.duration, up);
            Vector3 atTouchdown = yaw * radius;
            Vector3 tangent = Vector3.Cross(up, atTouchdown).normalized * direction;
            float reserve = Mathf.Clamp(leader < 2 ? horse.FrontStepReserve : horse.HindStepReserve, 0f, limit);
            if (leader < 2)
                reserve = FrontLandingReserve(leader, Quaternion.Inverse(yaw) * tangent, up, reserve);
            else
            {
                // An inward landing must not immediately trigger another crossing step.
                Vector3 outward = yaw * horse.transform.right * (leader == 2 ? -1f : 1f);
                float inward = -Vector3.Dot(tangent, outward);
                if (inward > 0.001f)
                {
                    float room = Vector3.Dot(atTouchdown, outward) - HindClearance - 0.01f;
                    reserve = Mathf.Min(reserve, Mathf.Max(0f, room) / inward);
                }
            }
            moving.landing += (atTouchdown - radius) + tangent * reserve;
            if (horse.IsMoving)
                moving.landing += Vector3.ProjectOnPlane(GetCharacterForward(), up) * (horse.horizontalSpeed * moving.duration);
        }
        moving.swinging = true;
    }

    // FinalIK centers a temporary Grounding root over the forefeet for the foreleg solver.
    private void UpdateForefeetGroundingRoot()
    {
        if (!groundingBaseRoot || !forefeetGroundingRoot || feet == null || feet.Length < 2)
            return;

        Vector3 forefeetCenter = Vector3.zero;
        int count = 0;
        for (int i = 0; i < 2; i++)
        {
            HorseFootPoseReader foot = feet[i];
            if (!foot || !foot.FootTransform)
                continue;

            forefeetCenter += foot.HasSampledPose ? foot.SampledFootPosition : foot.FootTransform.position;
            count++;
        }

        if (count == 0)
            return;

        forefeetCenter /= count;
        Vector3 direction = forefeetCenter - groundingBaseRoot.position;
        Vector3 up = groundingBaseRoot.up;
        Vector3 tangent = direction;
        Vector3.OrthoNormalize(ref up, ref tangent);
        forefeetGroundingRoot.position = direction.sqrMagnitude > 0.000001f
            ? groundingBaseRoot.position + tangent.normalized * direction.magnitude
            : groundingBaseRoot.position;
    }

    private Transform GetGroundingRoot(int index, HorseFootPoseReader foot)
    {
        if (index < 2 && forefeetGroundingRoot)
            return forefeetGroundingRoot;
        return groundingBaseRoot ? groundingBaseRoot : (foot.AnimationRoot ? foot.AnimationRoot : transform);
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
        Transform groundingRoot = GetGroundingRoot(index, foot);
        Vector3 up = groundingRoot ? groundingRoot.up : GetCharacterUp();
        Vector3 animatedHoof = probePosition;
        float lockWeight = index < turnFeet.Length ? turnWeight : 0f;
        TurnFoot turn = lockWeight > 0f ? turnFeet[index] : default;
        Vector3 lockUp = GetCharacterUp();
        Vector3 step = Vector3.zero;
        if (lockWeight > 0f)
        {
            // Limit the command while waiting for the other diagonal, never drag the stored anchor.
            step = Vector3.ClampMagnitude(Vector3.ProjectOnPlane(turn.point - animatedHoof, lockUp),
                Mathf.Max(0.01f, horse.TurnStepMaxDrift));
            turn.point = animatedHoof + step;
            step *= lockWeight;
        }
        float lift = turn.lift * lockWeight;
        probePosition += step;
        int poseVersion = foot.SampledPoseVersion;
        float sampleDeltaTime = poseVersion < 0 ? deltaTime :
            Mathf.Max(0f, foot.SampledPoseTime - state.previousProbeSampleTime);
        Vector3 probePrediction = Vector3.zero;
        float verticalProbeSpeed = 0f;
        if (state.hasPreviousProbe && sampleDeltaTime > 0f)
        {
            Vector3 probeVelocity = (probePosition - state.previousProbePosition) / sampleDeltaTime;
            verticalProbeSpeed = Vector3.Dot(probeVelocity, up);
            probePrediction = Vector3.ClampMagnitude(
                Vector3.ProjectOnPlane(probeVelocity, up) * groundProbePrediction,
                groundProbeHalfLength);
        }

        bool hasGroundSample = TryGetGroundSample(probePosition, probePrediction, up,
            groundingRoot ? groundingRoot.forward : GetCharacterForward(),
            groundingRoot ? groundingRoot.right : (horse ? horse.transform.right : transform.right),
            out GroundSample sample);
        state.previousProbePosition = probePosition;
        state.previousProbeSampleVersion = poseVersion;
        state.previousProbeSampleTime = poseVersion < 0 ? Time.time : foot.SampledPoseTime;
        state.hasPreviousProbe = true;

        Vector3 targetOffset = ikTargetOffsets != null && index < ikTargetOffsets.Length
            ? transform.TransformVector(ikTargetOffsets[index])
            : Vector3.zero;
        bool rootGrounded = horse && horse.kcc &&
                            (horse.kcc.GroundingStatus.FoundAnyGround || horse.HasGroundingGrace ||
                             horse.IsBlockedBySteepSlope);
        bool sampleUsable = hasGroundSample && Mathf.Abs(sample.distance) <= maxGroundDistance;
        bool useFallback = !sampleUsable && rootGrounded;
        latestGroundSampleValid[index] = sampleUsable;
        latestBodyFootOffsetValid[index] = false;
        if (sampleUsable)
        {
            latestGroundSamplePoints[index] = sample.point;
        }

        Vector3 correction = Vector3.zero;
        float groundingHeightOffset = index < 2
            ? forelegGroundingHeightOffset
            : hindLegGroundingHeightOffset;
        float rootYOffset = Vector3.Dot(probePosition -
            (groundingRoot.position - up * groundingHeightOffset), up);
        float heightFromGround = 0f;
        if (sampleUsable)
        {
            Vector3 groundNormal = sample.normal.sqrMagnitude > 0.0001f
                ? sample.normal.normalized
                : up;
            float upDotNormal = Vector3.Dot(up, groundNormal);
            Vector3 groundPointAtFoot = sample.point;
            if (Mathf.Abs(upDotNormal) > 0.01f)
            {
                float alongUp = Vector3.Dot(sample.point - probePosition, groundNormal) / upDotNormal;
                groundPointAtFoot = probePosition + up * alongUp;
            }
            heightFromGround = Vector3.Dot(probePosition - (groundPointAtFoot + up * footHeight), up) -
                               rootYOffset;
        }
        Quaternion groundTilt = Quaternion.identity;
        float groundPitch = 0f;
        float groundRoll = 0f;
        bool applyGroundCorrection = allowGroundIK && rootGrounded && sampleUsable;
        float offsetTarget = applyGroundCorrection
            ? Mathf.Clamp(heightFromGround, -maxGroundCorrectionDistance, maxGroundCorrectionDistance)
            : 0f;
        correction = -up * offsetTarget;
        if (applyGroundCorrection && sampleUsable)
        {
            Vector3 forward = Vector3.ProjectOnPlane(groundingRoot ? groundingRoot.forward : GetCharacterForward(), up).normalized;
            Vector3 right = Vector3.Cross(up, forward).normalized;
            groundPitch = Mathf.Atan2(Vector3.Dot(sample.normal, forward),
                Vector3.Dot(sample.normal, up)) * Mathf.Rad2Deg;
            groundRoll = -Mathf.Asin(Mathf.Clamp(Vector3.Dot(sample.normal, right), -1f, 1f)) *
                         Mathf.Rad2Deg;
            groundPitch = Mathf.Clamp(groundPitch, -maxFootPitchBackward, maxFootPitchForward);
            groundRoll = Mathf.Clamp(groundRoll, -maxFootRoll, maxFootRoll);
            groundTilt = Quaternion.AngleAxis(groundPitch, right) *
                                    Quaternion.AngleAxis(groundRoll, forward);
        }

        float correctionMoveStep = ikBlendSpeed * sampleDeltaTime;
        float correctionAlpha = ikBlendSpeed <= 0f ? 1f : correctionMoveStep;
        float groundOffset = -Vector3.Dot(state.groundCorrection, up);
        groundOffset = ikBlendSpeed <= 0f
            ? offsetTarget
            : Mathf.MoveTowards(groundOffset, offsetTarget, correctionMoveStep);
        groundOffset = Mathf.Lerp(groundOffset, offsetTarget, correctionAlpha);
        float legHeight = Vector3.Dot(probePosition - groundingRoot.position, up);
        float currentMaxOffset = Mathf.Clamp(maxGroundCorrectionDistance - legHeight,
            0f, maxGroundCorrectionDistance);
        groundOffset = Mathf.Clamp(groundOffset, -currentMaxOffset, groundOffset);
        state.groundCorrection = -up * groundOffset;
        latestBodyFootOffsetValid[index] = sampleUsable && rootGrounded && allowGroundIK;
        if (latestBodyFootOffsetValid[index])
            latestBodyFootOffsets[index] = -Vector3.Dot(state.groundCorrection, up);
        if (!state.hasGroundRotationOffset)
        {
            state.groundRotationOffset = Quaternion.identity;
            state.hasGroundRotationOffset = true;
        }
        float rotationAlpha = footRotationSpeed <= 0f ? 1f : footRotationSpeed * sampleDeltaTime;
        state.groundRotationOffset = Quaternion.Slerp(state.groundRotationOffset, groundTilt, rotationAlpha);
        Quaternion tilt = Quaternion.Slerp(Quaternion.identity, state.groundRotationOffset, footRotationWeight);
        // Keep the swing arc out of terrain sampling and pelvis compensation.
        Vector3 translation = targetOffset + state.groundCorrection + up * lift;
        Vector3 estimatedOffset = translation + step - Vector3.ProjectOnPlane(translation, lockUp) * lockWeight;
        // Estimate for diagnostics only. The job uses the current animated hoof offset.
        Vector3 finalTargetPosition = animatedHoof + estimatedOffset - tilt * (animatedHoof - fallback);
        float targetIKWeight = allowGroundIK && rootGrounded
            ? weight
            : 0f;
        TwoBoneIKConstraint ikConstraint = foot.IKConstraint;
        state.ikWeight = targetIKWeight;
        float effectiveWeight = state.ikWeight;
        float targetReachDistance = float.NaN;
        float maximumLegReach = float.NaN;
        float legReachExcess = 0f;
        if (applyGroundCorrection && effectiveWeight > 0f &&
            foot.Leg1Transform && foot.Leg2Transform && foot.Leg3Transform)
        {
            float upperLength = Vector3.Distance(foot.Leg1Transform.position, foot.Leg2Transform.position);
            float lowerLength = Vector3.Distance(foot.Leg2Transform.position, foot.Leg3Transform.position);
            maximumLegReach = upperLength + lowerLength - HorseFootTarget.ReachMargin;
            Vector3 targetDelta = finalTargetPosition - foot.SampledLeg1Position;
            targetReachDistance = targetDelta.magnitude;
            legReachExcess = Mathf.Max(0f, targetReachDistance - maximumLegReach);
        }
        float targetWriteStep = state.hasPreviousTarget
            ? Vector3.Distance(state.previousTargetPosition, finalTargetPosition)
            : 0f;
        if (ikConstraint && Mathf.Abs(ikConstraint.weight - effectiveWeight) > 0.0001f)
            ikConstraint.weight = effectiveWeight;
        foot.SetGroundLegRootRotationOffset(Quaternion.identity);
        foot.SetGroundIKTarget(new HorseFootTarget
        {
            translation = translation,
            anchor = turn.point,
            up = lockUp,
            lockWeight = lockWeight
        });
        foot.SetGroundIKTargetRotation(tilt);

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
                      $"rayOrigin={(probePosition + up * rayStartHeight + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"rayEnd={(probePosition + up * (rayStartHeight - rayLength) + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"center={FormatHit(sample.hitCenter, sample.centerHit, sample.validCenter)}, " +
                      $"front={FormatHit(sample.hitFront, sample.frontHit, sample.validFront)}, " +
                      $"side={FormatHit(sample.hitSide, sample.sideHit, sample.validSide)}, " +
                      $"capsule={FormatHit(sample.capsuleHit, sample.capsuleHitInfo, sample.capsuleValid)}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"sampleUsable={sampleUsable}, rootGrounded={rootGrounded}, fallback={useFallback}, " +
                      $"correctionActive={applyGroundCorrection}, " +
                      $"requestedCorrection={correction:F3}, " +
                      $"groundingRoot={(groundingRoot ? groundingRoot.name : "n/a")}, " +
                      $"groundingRootPosition={(groundingRoot ? groundingRoot.position.ToString("F3") : "n/a")}, " +
                      $"groundingUp={up:F3}, " +
                      $"groundingHeightOffset={groundingHeightOffset:F3}, rootYOffset={rootYOffset:F3}, " +
                      $"heightFromGround={heightFromGround:F3}, " +
                      $"offsetTarget={offsetTarget:F3}, currentMaxOffset={currentMaxOffset:F3}, " +
                      $"correctionMoveStep={correctionMoveStep:F4}, " +
                      $"correctionAlpha={correctionAlpha:F3}, " +
                      $"correctionGap={(correction - state.groundCorrection):F3}, " +
                      $"verticalSpeed={verticalProbeSpeed:F3}, " +
                      $"limitedFootPitch={groundPitch:F1}, limitedFootRoll={groundRoll:F1}, " +
                      $"maxCorrection={maxGroundCorrectionDistance:F3}, " +
                      $"targetReach={targetReachDistance:F3}/{maximumLegReach:F3}, " +
                      $"reachExcess={legReachExcess:F3}, " +
                      $"samplePoint={(hasGroundSample ? sample.point.ToString("F3") : "n/a")}, " +
                      $"sampleNormal={(hasGroundSample ? sample.normal.ToString("F3") : "n/a")}, " +
                      $"appliedCorrection={state.groundCorrection:F3}, " +
                      $"supportLocked={lockWeight == 1f && !turn.swinging}, swinging={turn.swinging}, " +
                      $"poseVersion={poseVersion}, probeDeltaTime={sampleDeltaTime:F4}, " +
                      $"probe={probePosition:F3}, animLeg3={fallback:F3}, " +
                      $"groundCorrection={state.groundCorrection:F3}, " +
                      $"supportPoint={turn.point:F3}, supportDrift={turn.drift:F3}, " +
                      $"offset={targetOffset:F3}, targetWriteStep={targetWriteStep:F4}, " +
                      $"turnStep={step:F3}, turnLift={lift:F3}, translation={translation:F3}, lastStreamTarget={foot.AnimationJobIKTargetPosition:F3}, targetScene={foot.IKTarget.position:F3}, " +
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

    private bool TryGetGroundSample(Vector3 probePosition, Vector3 prediction, Vector3 up,
        Vector3 rootForward, Vector3 rootRight, out GroundSample sample)
    {
        sample = default;
        Vector3 forward = Vector3.ProjectOnPlane(rootForward, up);
        if (forward.sqrMagnitude < 0.0001f)
            forward = Vector3.ProjectOnPlane(Vector3.forward, up);
        forward.Normalize();
        Vector3 right = Vector3.ProjectOnPlane(rootRight, up).normalized;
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
