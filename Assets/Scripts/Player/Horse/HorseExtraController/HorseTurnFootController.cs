using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(Horse))]
public sealed class HorseTurnFootController : MonoBehaviour
{
    [Header("前蹄")]
    [SerializeField, Min(0.04f), Tooltip("转向侧迈步时间（秒）")] private float leadStepDuration = 0.52f;
    [SerializeField, Min(0.04f), Tooltip("跟随侧迈步时间（秒）")] private float turnStepDuration = 0.44f;
    [SerializeField, Min(0f), Tooltip("转向侧落地后预留时间（秒）")] private float leadStepReserveTime = 0.6f;
    [SerializeField, Min(0f), Tooltip("跟随侧落地后预留时间（秒）")] private float followStepReserveTime = 0.3f;
    [SerializeField, Min(0.01f), Tooltip("预测跟进的偏移阈值（米）")] private float frontStepTrigger = 0.2f;

    [Header("后蹄")]
    [SerializeField, Min(0.04f), Tooltip("后蹄迈步时间（秒）")] private float hindStepDuration = 0.38f;
    [SerializeField, Min(0f), Tooltip("后蹄落点预留距离（米）")] private float hindStepReserve = 0.15f;
    [SerializeField, Min(0.01f), Tooltip("后蹄迈步偏移阈值（米）")] private float hindStepTrigger = 0.30f;

    [Header("通用")]
    [SerializeField, Min(0f), Tooltip("转向抬蹄高度上限，后蹄另限 3 cm（米）")] private float turnStepHeight = 0.10f;
    [SerializeField, Min(0.01f), Tooltip("最大支撑偏移（米）")] private float turnStepMaxDrift = 0.45f;
    [SerializeField, Min(0f), Tooltip("退出转向的过渡时间（秒）")] private float turnStepExitTime = 0.15f;

    [SerializeField, Range(0f, 30f), Tooltip("转向时单腿根骨的最大局部补偿角度（度），0 关闭")]
    private float rootAngleLimit = 10f;
    internal float RootAngleLimit => rootAngleLimit;

    private const float MinFrontWidthRatio = 0.75f;
    private const float MaxFrontWidthRatio = 1.70f;
    private float rigScale = 1f;
    private float HindClearance => 0.06f * rigScale;
    private float HindSlideRadius => 0.10f * rigScale;
    internal const float MaxSupportYaw = 30f;

    internal struct TurnFoot
    {
        public Vector3 point, landing;
        public Vector3 localForward, heading, landingHeading;
        public float drift, lift, peakLift, liftBias;
        public float elapsed, duration, yawRate;
        public bool swinging, backingSwing;
        public float peakShift;
    }

    [System.Flags]
    private enum StepReason { None = 0, Opening = 1, Prediction = 2, Drift = 4, Yaw = 8, Spread = 16, Clearance = 32, Recovery = 64 }

    private struct StepTrace
    {
        public int id, landingPose;
        public float yawRate, supportStart, startTime, requested, widthChange, driftCut, reachCut, clearanceCut, maxJobCut;
        public Vector3 start, planned, end, up;
        public bool pending;
        public int cutPose, cutState;
        public float maxRootAngle, cutProgress, cutLift, cutUpper, cutLower, cutPhase;
        public Vector3 cutRoot;
    }

    private readonly StepTrace[] traces = new StepTrace[4];
    private int stepId;

    private readonly TurnFoot[] turnFeet = new TurnFoot[4];
    private float turnWeight;
    internal float DriftLimit => Mathf.Max(0.01f, turnStepMaxDrift);
    private float previousSpeed, pivotPause;
    internal bool TargetStationary { get; private set; }
    internal bool DiagonalPivot { get; private set; }
    internal bool BrakingTurn { get; private set; }
    private bool finishingBacking;
    private int settledDiagonals;
    internal bool FinishingBacking => finishingBacking;
    internal bool FinishingTurn { get; private set; }
    internal bool BridgingBacking => finishingBacking || FinishingTurn || ReadyForBacking;
    internal bool ReadyForBacking { get; private set; }
    internal TurnFoot ReadTurnFoot(int i) => turnFeet[i];

    internal int FirstBackingDiagonal()
    {
        // Let the pair whose most recent touchdown was earlier move first.
        float left = Mathf.Max(traces[0].supportStart, traces[3].supportStart);
        float right = Mathf.Max(traces[1].supportStart, traces[2].supportStart);
        return left <= right ? 0 : 1;
    }

    private void AdoptBacking(HorseLocomotionFootController travel, float dt)
    {
        turnWeight = 1f;
        turnDirection = 0;
        hindSupportSlide = Vector3.zero;
        System.Array.Clear(exits, 0, exits.Length);
        for (int i = 0; i < 4; i++)
        {
            var plan = travel.ReadPlan(i);
            traces[i] = new StepTrace { supportStart = Time.fixedTime };
            float duration = Mathf.Max(dt, plan.remainingSwing / Mathf.Max(0.0001f, 1f - plan.progress));
            turnFeet[i] = new TurnFoot
            {
                point = plan.planted ? groundIK.BackingTakeoff(i, feet[i], plan.point) : plan.point,
                heading = plan.heading, localForward = plan.localForward,
                // Keep the outgoing swing trajectory through the motor's zero-speed interval.
                landing = plan.earlyLift ? plan.point : travel.BackingLanding(i),
                landingHeading = plan.heading,
                swinging = !plan.planted, duration = duration, elapsed = plan.progress * duration,
                backingSwing = !plan.planted, peakShift = plan.peakShift,
                peakLift = plan.swingHeight, lift = plan.lift, yawRate = horse.TurnYawRate
            };
        }
        settledDiagonals = 0;
        settlingTurn = false;
        finishingBacking = true;
    }

    private bool TrySettleBacking()
    {
        // Each diagonal gets at most one recovery step, even if Idle keeps moving.
        int pair = -1;
        float largest = 0.06f * rigScale;
        for (int i = 0; i < 4; i++)
        {
            int diagonal = i < 2 ? i : 3 - i;
            if ((settledDiagonals & (1 << diagonal)) != 0 || turnFeet[i].drift <= largest) continue;
            largest = turnFeet[i].drift;
            pair = diagonal;
        }
        if (pair < 0) return false;
        settledDiagonals |= 1 << pair;
        for (int j = 0; j < 2; j++)
        {
            int i = j == 0 ? pair : 3 - pair;
            ref TurnFoot foot = ref turnFeet[i];
            if (foot.drift <= 0.06f * rigScale) continue;
            foot.landing = feet[i].SampledFootPosition;
            foot.landingHeading = horse.transform.forward;
            foot.elapsed = 0f;
            foot.duration = Mathf.Clamp(0.25f + foot.drift / rigScale * 0.3f, 0.28f, 0.4f);
            foot.peakLift = Mathf.Clamp(foot.drift * 0.25f, 0.05f * rigScale, 0.09f * rigScale);
            foot.swinging = true;
        }
        return true;
    }

    // The two endpoints are the moving animation and the stationary world anchor.
    // Keep a separate residual for each hoof, including interrupted transitions.
    internal struct PlanarHandoff
    {
        private bool initialized, stationary;
        private Vector3 lastPosition, lastVelocity, lastTravel, offset, velocity;
        private Vector3 startOffset, releaseVelocity;
        private float elapsed, duration;

        internal bool NeedsPreview(bool useAnchor) =>
            initialized && (stationary != useAnchor || elapsed < duration || startOffset.sqrMagnitude > 0f);

        internal Vector3 Evaluate(Vector3 travel, Vector3 anchor, bool useAnchor,
            Vector3 up, float dt, float window, float support, float maxOffset)
        {
            Vector3 target = useAnchor ? anchor : travel;
            if (dt <= 0f) { this = default; return Vector3.zero; }
            if (initialized && stationary != useAnchor)
            {
                // At capture the anchor is at rest. On release the moving pose
                // has already been sampled while the hoof was planted.
                Vector3 previousTarget = useAnchor ? anchor : lastTravel;
                offset = Vector3.ProjectOnPlane(lastPosition - previousTarget, up);
                velocity = Vector3.ProjectOnPlane(lastVelocity - (target - previousTarget) / dt, up);
                elapsed = 0f;
                duration = Mathf.Max(0f, window);
            }
            stationary = useAnchor;
            elapsed += dt;
            Vector3 residual = Vector3.zero;
            if (elapsed < duration)
            {
                // Cubic Hermite: match the outgoing position and velocity, then
                // reach zero displacement and zero derivative at the end.
                float t = elapsed / duration;
                float u = 1f - t;
                residual = Vector3.ProjectOnPlane(
                    (offset * (1f + 2f * t) + velocity * elapsed) * (u * u), up);
            }
            // Keep the first stance close to the previous world contact. The cap
            // leaves room for the leg to extend as Idle blends into Walk.
            if (useAnchor) startOffset = releaseVelocity = Vector3.zero;
            else if (initialized && (support > 0f || startOffset.sqrMagnitude > 0f))
            {
                Vector3 hold = Vector3.ProjectOnPlane(lastPosition - target - residual, up);
                Vector3 released = Vector3.SmoothDamp(startOffset, Vector3.zero, ref releaseVelocity,
                    .10f, Mathf.Infinity, dt);
                releaseVelocity *= 1f - support;
                startOffset = Vector3.Lerp(released, Vector3.ClampMagnitude(hold, maxOffset), support);
                if (startOffset.sqrMagnitude < 1e-8f) startOffset = releaseVelocity = Vector3.zero;
                residual += startOffset;
            }
            Vector3 position = target + residual;
            lastVelocity = initialized ? (position - lastPosition) / dt : Vector3.zero;
            lastPosition = position;
            lastTravel = travel;
            initialized = true;
            return residual;
        }
    }

    private readonly PlanarHandoff[] handoffs = new PlanarHandoff[4];

    internal Vector3 Handoff(int index, Vector3 travel, Vector3 anchor, Vector3 up, float dt,
        bool useAnchor, float support, bool preview = false)
    {
        if (preview)
        {
            if (support <= 0f && !handoffs[index].NeedsPreview(useAnchor)) return Vector3.zero;
            var copy = handoffs[index];
            return copy.Evaluate(travel, anchor, useAnchor, up, dt, turnStepExitTime * 2f, support, .35f * rigScale);
        }
        return handoffs[index].Evaluate(travel, anchor, useAnchor, up, dt,
            turnStepExitTime * 2f, support, .35f * rigScale);
    }
    private struct LiftExit
    {
        public float time, duration, start, height, peakShift;
        public bool diagonal;
    }
    private readonly LiftExit[] exits = new LiftExit[4];

    // A moving hoof can finish its vertical arc after releasing its world anchor.
    private void AdvanceLiftExit(float dt, bool leaving)
    {
        for (int i = 0; i < exits.Length; i++)
        {
            ref LiftExit exit = ref exits[i];
            if (!leaving) { exit = default; continue; }
            ref TurnFoot foot = ref turnFeet[i];
            if (exit.duration == 0f && turnWeight > 0f && foot.swinging && foot.duration > 0f)
            {
                float remaining = foot.duration - foot.elapsed;
                exit.duration = Mathf.Min(remaining, 2f * turnStepExitTime);
                exit.start = foot.elapsed / foot.duration;
                exit.diagonal = foot.backingSwing;
                exit.peakShift = foot.peakShift;
                exit.height = foot.peakLift * HandoffWeight(turnWeight, true, foot.lift, foot.peakLift);
            }
            exit.time += dt;
        }
    }
    private int turnDirection;
    private Vector3 hindSupportSlide;
    private bool leadPending;
    private bool waitingForFollow;
    private readonly StepTrace[] landings = new StepTrace[4];

    // Normalized time, value and matching in/out slopes keep velocity continuous.
    private readonly AnimationCurve frontTravel = new AnimationCurve(
        new Keyframe(0f, 0f, 0f, 0f), new Keyframe(0.20f, 0.05f, 0.55f, 0.55f),
        new Keyframe(0.45f, 0.40f, 1.6f, 1.6f), new Keyframe(0.75f, 0.90f, 0.85f, 0.85f),
        new Keyframe(1f, 1f, 0f, 0f));
    private readonly AnimationCurve frontLift = new AnimationCurve(
        new Keyframe(0f, 0f, 0f, 0f), new Keyframe(0.20f, 0.65f, 2.0f, 2.0f),
        new Keyframe(0.45f, 1f, 0f, 0f), new Keyframe(0.75f, 0.55f, -2f, -2f),
        new Keyframe(1f, 0f, 0f, 0f));
    private bool settlingTurn;

    private Horse horse;
    private HorseGroundFootIK groundIK;
    private HorseFootPoseReader[] feet;

    private void Awake() => horse = GetComponent<Horse>();

    private void OnDisable()
    {
        turnWeight = 0f;
        previousSpeed = 0f;
        finishingBacking = FinishingTurn = ReadyForBacking = false;
        System.Array.Clear(exits, 0, exits.Length);
        System.Array.Clear(handoffs, 0, handoffs.Length);
        TargetStationary = false;
        settlingTurn = false;
    }

    internal static float HandoffWeight(float remaining, bool swinging, float lift, float peak)
    {
        float airborne = swinging && peak > 0f ? Mathf.Clamp01(lift / peak) : 0f;
        float t = Mathf.SmoothStep(0f, 1f, remaining);
        return t + airborne * t * (1f - t);
    }

    private float LiftCurve(int index, float t)
    {
        if (index < 2) return frontLift.Evaluate(t);
        float phase = t < 0.45f ? t / 0.45f : (1f - t) / 0.55f;
        return Mathf.SmoothStep(0f, 1f, phase);
    }

    internal float GetStep(int index, Vector3 animatedHoof, Vector3 lockUp, out TurnFoot turn, out Vector3 step)
    {
        float lockWeight = index < turnFeet.Length ? turnWeight : 0f;
        turn = lockWeight > 0f ? turnFeet[index] : default;
        if (lockWeight > 0f && lockWeight < 1f)
        {
            // Release planted feet first. A raised hoof keeps its arc while the
            // same exit window blends it toward the moving pose.
            lockWeight = HandoffWeight(lockWeight, turn.swinging, turn.lift, turn.peakLift);
        }
        turn.lift *= lockWeight;
        if (index < exits.Length)
        {
            ref LiftExit exit = ref exits[index];
            if (exit.time < exit.duration)
            {
                float phase = Mathf.Lerp(exit.start, 1f, exit.time / exit.duration);
                float height = exit.diagonal
                    ? HorseLocomotionFootController.BackingArc(phase, exit.peakShift)
                    : LiftCurve(index, phase);
                turn.lift = Mathf.Max(turn.lift, height * exit.height);
            }
        }
        step = Vector3.zero;
        if (lockWeight > 0f)
        {
            step = Vector3.ProjectOnPlane(turn.point - animatedHoof, lockUp);
            if (!finishingBacking && !FinishingTurn)
                step = Vector3.ClampMagnitude(step, Mathf.Max(0.01f, turnStepMaxDrift));
            turn.point = animatedHoof + step;
            step *= lockWeight;
        }
        return lockWeight;
    }

    // Called once per sampled pose by Ground IK, before terrain sampling and target writes.
    internal void AdvanceTurn(HorseGroundFootIK source, HorseFootPoseReader[] readers, bool allowGroundIK, float dt)
    {
        rigScale = horse ? horse.RigScale : 1f;
        bool wasTurning = TargetStationary;
        bool wasPivoting = DiagonalPivot;
        BrakingTurn = DiagonalPivot = TargetStationary = FinishingTurn = ReadyForBacking = false;
        groundIK = source;
        feet = readers;
        if (!allowGroundIK || !horse || !horse.IsStableGrounded || feet.Length < 4)
        {
            turnWeight = 0f;
            previousSpeed = 0f;
            finishingBacking = false;
            System.Array.Clear(exits, 0, exits.Length);
            System.Array.Clear(handoffs, 0, handoffs.Length);
            settlingTurn = false;
            return;
        }

        if (source.DebugOnFootIKTarget)
            ReadStepResults();
        Vector3 up = horse.transform.up;
        float speed = Mathf.Abs(horse.horizontalSpeed);
        bool stoppedThisPose = previousSpeed > 0.1f && !horse.IsMoving;
        float speedDrop = previousSpeed - speed;
        previousSpeed = speed;
        bool steering = Mathf.Abs(horse.TurnYawRate) > 0.01f;
        var travel = source.ActiveLocomotion;
        // Keep one diagonal clock through reverse <-> pivot, including the zero-yaw tick.
        BrakingTurn = horse.horizontalSpeed > .1f && speedDrop > 0f &&
            horse.StationaryYawRate * horse.TurnYawRate > 0f;
        // Start the pivot during the last quarter second, while Walk fades into Idle.
        bool approachingStop = BrakingTurn && speed < 1.5f * rigScale &&
            speed * dt <= speedDrop * .24f;
        // Separate entry and exit speeds. A short gap between A and D should not
        // discard the current diagonal and start a second step on the next tick.
        bool pivotInput = Mathf.Abs(horse.StationaryYawRate) > .01f;
        pivotPause = pivotInput || !wasPivoting ? 0f : pivotPause + dt;
        // Once forward travel starts, let Walk inherit the diagonal immediately.
        // Only braking may retain a pivot above the stationary speed threshold.
        bool keepPivot = wasPivoting && horse.horizontalSpeed >= 0f &&
            (!horse.IsMoving || speedDrop > 0f) &&
            speed < 1.5f * rigScale && (pivotInput || pivotPause < turnStepExitTime);
        DiagonalPivot = (keepPivot || (pivotInput && (!horse.IsMoving || approachingStop))) &&
            travel && travel.TryGroundState(horse.anim, out _);
        if (DiagonalPivot && turnWeight <= 0f)
        {
            if (!travel.HasDiagonalPlan) System.Array.Clear(exits, 0, exits.Length);
            finishingBacking = settlingTurn = false;
            return;
        }
        bool fromBacking = travel && travel.HasDiagonalPlan && !DiagonalPivot &&
            (!horse.IsMoving || horse.horizontalSpeed > .1f);
        if (fromBacking)
        {
            for (int i = 0; i < 4; i++)
                if (!feet[i] || !feet[i].HasSampledPose) return;
            AdoptBacking(travel, dt);
            stoppedThisPose = false;
        }
        bool toBacking = travel && turnWeight > 0f &&
            (DiagonalPivot || (wasTurning && horse.horizontalSpeed < -0.1f));
        if (toBacking && !turnFeet[0].swinging && !turnFeet[1].swinging &&
            !turnFeet[2].swinging && !turnFeet[3].swinging)
        {
            ReadyForBacking = true;
            finishingBacking = settlingTurn = false;
            turnWeight = 0f;
            System.Array.Clear(exits, 0, exits.Length);
            return;
        }
        FinishingTurn = toBacking;
        if (horse.IsMoving) finishingBacking = false;
        float stationaryShare = steering ? 1f - HorseLocomotionFootController.TravelBlend(speed / rigScale) : 0f;
        // KCC may still report the travelling yaw on the first stationary sample.
        // Start only the opening hoof while braking. Use the upcoming stationary
        // heading, not the faster yaw or the reversed steering of a backing horse.
        bool entering = stationaryShare > 0f && horse.horizontalSpeed >= 0f &&
            horse.StationaryYawRate * horse.TurnYawRate > 0f &&
            (horse.IsMoving || stoppedThisPose) && speedDrop > 0f &&
            (speed - 0.1f) * dt <= speedDrop * turnStepExitTime;
        bool turning = entering || (steering && !horse.IsMoving && !stoppedThisPose);
        AdvanceLiftExit(dt, horse.IsMoving && !entering && !toBacking);
        if (turnWeight == 0f)
        {
            if (stationaryShare <= 0f || (horse.IsMoving && !entering)) return;
            for (int i = 0; i < 4; i++)
            {
                if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform) return;
                traces[i] = new StepTrace { supportStart = Time.fixedTime };
                // Calibrate each bone separately: mirrored legs need not share a local forward axis.
                Vector3 forward = horse.transform.forward;
                // Capture the solved hoof, including the outgoing travel correction.
                Vector3 start = feet[i].FootTransform.position;
                turnFeet[i] = new TurnFoot
                {
                    point = start,
                    landing = start,
                    localForward = Quaternion.Inverse(feet[i].SampledLeg3Rotation) * forward,
                    heading = forward
                };
            }
            turnDirection = 0;
            hindSupportSlide = Vector3.zero;
        }

        // Keep one continuous blend through stops, restarts and changes of direction.
        // During the overlap the other three hooves stay in support.
        bool release = horse.IsMoving || (stoppedThisPose && steering) || (!steering && !settlingTurn);
        float targetWeight = steering && (!horse.IsMoving || entering) ? stationaryShare : release ? 0f : 1f;
        if (toBacking || finishingBacking) targetWeight = 1f;
        if (targetWeight <= 0f && turnWeight <= 0f) return;
        if (turnWeight != targetWeight)
        {
            turnWeight = turnStepExitTime > 0f
                ? Mathf.MoveTowards(turnWeight, targetWeight, dt / turnStepExitTime)
                : targetWeight;
            if (turnWeight == 0f) return;
        }

        TargetStationary = targetWeight > 0f;
        int direction = turning ? (horse.TurnYawRate > 0f ? 1 : -1) : 0;
        if (direction != turnDirection)
        {
            turnDirection = direction;
            hindSupportSlide = Vector3.zero;
            leadPending = turning;
            waitingForFollow = false;
        }
        // Positive Unity yaw turns right. The first front step opens space for the other side.
        int insideFront = direction > 0 ? 1 : 0;
        float limit = Mathf.Max(0.01f, turnStepMaxDrift);
        float frontLimit = Mathf.Min(limit, 0.30f * rigScale);
        float frontTrigger = Mathf.Clamp(frontStepTrigger, 0.01f, frontLimit);
        float hindLimit = Mathf.Min(hindStepTrigger, limit);
        int hindCandidate = -1;
        StepReason hindReason = StepReason.None;
        float highestPriority = 0f;
        if (turning || release) settlingTurn = turning;
        Vector3 center = horse.transform.position;
        bool anySwing = false;
        // Apply the planned support adjustment before either hind hoof is evaluated.
        if (turning && hindSupportSlide.sqrMagnitude > 0f)
        {
            int movingIndex = turnFeet[2].swinging ? 2 : 3;
            ref TurnFoot moving = ref turnFeet[movingIndex];
            if (moving.swinging)
            {
                float a = Mathf.SmoothStep(0f, 1f, moving.elapsed / moving.duration);
                float b = Mathf.SmoothStep(0f, 1f, (moving.elapsed + dt) / moving.duration);
                turnFeet[5 - movingIndex].point += hindSupportSlide * (b - a);
            }
        }
        // Advance every hoof before testing either side's support distance.
        for (int i = 0; i < 4; i++)
        {
            if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform)
            {
                turnWeight = 0f;
                TargetStationary = false;
                return;
            }
            ref TurnFoot foot = ref turnFeet[i];
            Vector3 ideal = feet[i].SampledFootPosition;
            if (foot.swinging)
            {
                float previous = foot.backingSwing ? HorseLocomotionFootController.BackingTravel(foot.elapsed / foot.duration)
                    : i < 2 ? frontTravel.Evaluate(foot.elapsed / foot.duration)
                    : Mathf.SmoothStep(0f, 1f, foot.elapsed / foot.duration);
                foot.elapsed = Mathf.Min(foot.duration, foot.elapsed + dt);
                float t = Mathf.Clamp01(foot.elapsed / foot.duration);
                float progress = foot.backingSwing ? HorseLocomotionFootController.BackingTravel(t)
                    : i < 2 ? frontTravel.Evaluate(t) : Mathf.SmoothStep(0f, 1f, t);
                float remainingBlend = t >= 1f ? 1f : (progress - previous) / Mathf.Max(0.00001f, 1f - previous);
                // Retarget from the current point if the predicted turn ends or reverses.
                if (!foot.backingSwing && t < 0.8f && (!turning || horse.TurnYawRate * foot.yawRate < 0f))
                {
                    foot.landing = ideal;
                    foot.landingHeading = horse.transform.forward;
                }
                float yaw = Vector3.SignedAngle(foot.heading, foot.landingHeading, up);
                foot.heading = Quaternion.AngleAxis(yaw * remainingBlend, up) * foot.heading;
                foot.point = i < 2 && !finishingBacking
                    ? FrontStepArc(foot.point, foot.landing, center, up, remainingBlend)
                    : Vector3.Lerp(foot.point, foot.landing, remainingBlend);
                float height = foot.backingSwing ? HorseLocomotionFootController.BackingArc(t, foot.peakShift) : LiftCurve(i, t);
                foot.lift = foot.peakLift * (height + foot.liftBias * height * (1f - height));
                foot.swinging = t < 1f;
                if (!foot.swinging)
                {
                    foot.backingSwing = false;
                    foot.lift = 0f;
                    ref StepTrace trace = ref traces[i];
                    trace.supportStart = Time.fixedTime;
                    trace.pending = source.DebugOnFootIKTarget && trace.id != 0;
                    trace.landingPose = feet[i].SampledPoseVersion;
                    trace.end = foot.point;
                    trace.yawRate = foot.yawRate;
                    landings[i] = trace;
                    trace.id = 0;
                    if (turning && i == 1 - insideFront) waitingForFollow = false;
                }
            }

            foot.drift = Vector3.ProjectOnPlane(foot.point - ideal, up).magnitude;
            anySwing |= foot.swinging;
            if (finishingBacking || i < 2 || foot.swinging || release) continue;

            StepReason reason = turning ? StepReason.None : StepReason.Recovery;
            float priority = 0f;
            if (turning)
            {
                Vector3 outward = Vector3.ProjectOnPlane(horse.transform.right, up).normalized;
                if (i == 2) outward = -outward;
                Vector3 offset = Vector3.ProjectOnPlane(foot.point - ideal, up);
                bool ahead = Vector3.Dot(offset, Vector3.Cross(up, ideal - center)) * horse.TurnYawRate > 0f;
                if (!ahead)
                {
                    // Slide only a quarter of the excess since touchdown, never a fraction per frame.
                    float excursion = Vector3.ProjectOnPlane(foot.landing - ideal, up).magnitude;
                    float slide = Mathf.Max(0f, excursion - HindSlideRadius) * 0.25f;
                    float used = Vector3.ProjectOnPlane(foot.point - foot.landing, up).magnitude;
                    offset = Vector3.MoveTowards(offset, Vector3.zero, Mathf.Max(0f, slide - used));
                }
                float clearance = Vector3.Dot(ideal + offset - center, outward);
                if (clearance <= HindClearance)
                {
                    reason |= StepReason.Clearance;
                    priority = limit + HindClearance - clearance;
                    offset += outward * (HindClearance - clearance);
                }
                // When waiting would exhaust the opposite support, give the hoof
                // with less remaining clearance or drift allowance the first step.
                else if (!ahead && !turnFeet[5 - i].swinging &&
                         (clearance < HindClearance + 0.09f * rigScale || offset.magnitude > hindLimit * 0.4f) &&
                         HindSupportRoom(5 - i, center, up, hindLimit, out _) < 0.04f * rigScale)
                {
                    reason |= StepReason.Prediction;
                    float room = Mathf.Min(clearance - HindClearance, hindLimit - offset.magnitude);
                    priority = hindLimit - room;
                }
                if (source.DebugOnFootIKTarget)
                {
                    if (!ahead && offset.magnitude >= hindLimit) reason |= StepReason.Drift;
                    if (NeedsYawStep(foot, up)) reason |= StepReason.Yaw;
                }
                if ((!ahead && offset.magnitude >= hindLimit) || NeedsYawStep(foot, up))
                    priority = Mathf.Max(priority, Mathf.Max(hindLimit, offset.magnitude));
                foot.point = ideal + Vector3.ClampMagnitude(offset, limit);
                foot.drift = Vector3.Distance(foot.point, ideal);
            }
            else if (settlingTurn && foot.drift > HindSlideRadius)
                priority = foot.drift;

            if (priority > highestPriority)
            {
                highestPriority = priority;
                hindCandidate = i;
                hindReason = reason;
            }
        }
        if (finishingBacking || toBacking)
        {
            if (finishingBacking && !anySwing)
            {
                if (!turning)
                {
                    settlingTurn = false;
                    if (TrySettleBacking()) return;
                }
                if (traces[insideFront].supportStart == Time.fixedTime) leadPending = false;
                finishingBacking = false;
            }
            return;
        }
        if (release)
        {
            if (entering && leadPending && !turnFeet[insideFront].swinging)
            {
                BeginTurnStep(insideFront, direction, up, center, limit, StepReason.Opening, true);
                leadPending = false;
                waitingForFollow = true;
            }
            return;
        }

        bool leadFront = turning && NeedsLeadStep(1 - insideFront, frontTrigger, leadStepDuration, center, up);
        Vector3 right = Vector3.ProjectOnPlane(horse.transform.right, up).normalized;
        float naturalWidth = FrontWidth(right);
        float supportWidth = Vector3.Dot(turnFeet[1].point - turnFeet[0].point, right);
        bool spread = naturalWidth > 0.001f && supportWidth >= naturalWidth * MaxFrontWidthRatio - 0.01f;
        for (int slot = 0; slot < 2; slot++)
        {
            // Plan the opening hoof first for both turn directions.
            int i = turning && insideFront == 1 ? 1 - slot : slot;
            ref TurnFoot foot = ref turnFeet[i];
            if (foot.swinging) continue;

            StepReason reason = !turning && settlingTurn && foot.drift >= Mathf.Min(0.075f * rigScale, frontTrigger)
                ? StepReason.Recovery : StepReason.None;
            if (turning)
            {
                Vector3 ideal = feet[i].SampledFootPosition;
                bool ahead = Vector3.Dot(foot.point - ideal, Vector3.Cross(up, ideal - center)) * horse.TurnYawRate > 0f;
                if (!ahead && foot.drift >= frontLimit) reason |= StepReason.Drift;
                if (NeedsYawStep(foot, up)) reason |= StepReason.Yaw;
                if (i == insideFront)
                {
                    if (leadPending) reason |= StepReason.Opening;
                    if (!waitingForFollow && leadFront && !ahead && !spread) reason |= StepReason.Prediction;
                }
                else if (spread && !ahead && foot.drift >= frontTrigger)
                    reason |= StepReason.Spread;
            }
            if (reason == StepReason.None) continue;

            BeginTurnStep(i, direction, up, center, limit, reason);
            anySwing = true;
            if (turning && i == insideFront)
            {
                leadPending = false;
                waitingForFollow = true;
            }
        }

        // Always keep one hind hoof planted, including reversal and recovery steps.
        if (hindCandidate >= 0 && !turnFeet[2].swinging && !turnFeet[3].swinging)
        {
            BeginTurnStep(hindCandidate, direction, up, center, limit, hindReason);
            anySwing = true;
        }

        if (!turning && !anySwing)
        {
            settlingTurn = false;
            // Fade through the same weight path on the following update.
        }
    }

    // Signed room left under the planted hoof at the other hoof's predicted touchdown.
    private float HindSupportRoom(int index, Vector3 center, Vector3 up, float limit, out Vector3 relief)
    {
        float duration = Mathf.Max(0.04f, hindStepDuration);
        Quaternion yaw = Quaternion.AngleAxis(horse.TurnYawRate * duration, up);
        Vector3 travel = horse.IsMoving ? horse.transform.forward * (horse.horizontalSpeed * duration) : Vector3.zero;
        Vector3 planted = Vector3.ProjectOnPlane(turnFeet[index].point - center - travel, up);
        Vector3 ideal = yaw * Vector3.ProjectOnPlane(feet[index].SampledFootPosition - center, up);
        Vector3 outward = yaw * horse.transform.right * (index == 2 ? -1f : 1f);
        float sideRoom = Vector3.Dot(planted, outward) - HindClearance;
        Vector3 offset = planted - ideal;
        float driftRoom = limit - offset.magnitude;
        relief = sideRoom < driftRoom ? outward : -offset.normalized;
        return Mathf.Min(sideRoom, driftRoom);
    }

    private bool NeedsYawStep(TurnFoot foot, Vector3 up)
    {
        float lag = Vector3.SignedAngle(foot.heading, horse.transform.forward, up);
        // A hoof already pointing into the turn can wait for the body to catch up.
        return lag * Mathf.Sign(horse.TurnYawRate) >= MaxSupportYaw;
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

    private float FrontWidth(Vector3 right)
    {
        return Vector3.Dot(feet[1].SampledFootPosition - feet[0].SampledFootPosition, right);
    }

    private Vector3 PredictRootShift(int index, Vector3 target, float reach)
    {
        Vector3 arm = feet[index].DebugSnapshots[0].rootArm;
        Quaternion delta = HorseFootTarget.RootCorrection(arm, target, reach, rootAngleLimit * turnWeight);
        return delta * arm - arm;
    }

    private Vector3 PlanFrontLanding(int index, Vector3 nominal, Vector3 offset, Quaternion yaw,
        Vector3 center, Vector3 up, float limit)
    {
        Vector3 right = Vector3.ProjectOnPlane(horse.transform.right, up).normalized;
        float width = FrontWidth(right);
        Vector3 lateral = yaw * right * (index == 0 ? -1f : 1f);
        ref TurnFoot other = ref turnFeet[1 - index];
        Vector3 support = other.point;
        if (other.swinging)
        {
            // Match the other hoof's remaining arc at this hoof's touchdown time.
            float now = frontTravel.Evaluate(other.elapsed / other.duration);
            float then = frontTravel.Evaluate(Mathf.Min(1f, (other.elapsed + turnFeet[index].duration) / other.duration));
            float blend = (then - now) / Mathf.Max(0.00001f, 1f - now);
            support = FrontStepArc(other.point, other.landing, center, up, blend);
        }

        float requested = offset.magnitude;
        // Evaluate spacing at touchdown, including the planned advance.
        if (width > 0.001f)
        {
            float span = Vector3.Dot(nominal + offset - support, lateral);
            float desired = Mathf.Clamp(span, width * MinFrontWidthRatio, width * MaxFrontWidthRatio);
            offset += lateral * (desired - span);
        }
        // Leg reach takes priority if the requested stance cannot be reached.
        Vector3 direction = offset.normalized;
        float distance = Mathf.Min(offset.magnitude, limit);
        Vector3 radius = Vector3.ProjectOnPlane(nominal - center, up);
        Vector3 localDirection = Quaternion.Inverse(yaw) * direction;
        // Re-evaluate the hoof lever after shortening the planned lead angle.
        for (int pass = 0; pass < 3 && distance > 0f; pass++)
        {
            float angle = Vector3.SignedAngle(radius, radius + direction * distance, up);
            Vector3 leg = groundIK.FrontReachVector(index, up, Mathf.Clamp(angle, -MaxSupportYaw, MaxSupportYaw), out float reach);
            leg -= PredictRootShift(index, leg + localDirection * distance, reach);
            if ((leg + localDirection * distance).sqrMagnitude <= reach * reach + 1e-6f) break;
            float along = Vector3.Dot(leg, localDirection);
            float remaining = reach * reach - leg.sqrMagnitude + along * along;
            distance = remaining <= 0f ? 0f : Mathf.Clamp(Mathf.Sqrt(remaining) - along, 0f, distance);
        }
        if (groundIK.DebugOnFootIKTarget)
        {
            ref StepTrace trace = ref traces[index];
            trace.requested = requested;
            trace.widthChange = offset.magnitude - requested;
            trace.driftCut = Mathf.Max(0f, offset.magnitude - limit);
            trace.reachCut = Mathf.Min(offset.magnitude, limit) - distance;
        }
        return nominal + direction * distance;
    }

    // Sample the planned arc at takeoff, mid-swing and descent. Increase clearance
    // before the step starts instead of changing its amplitude during the swing.
    private float PlanFrontLift(int index, Vector3 center, Vector3 up, float peak)
    {
        ref TurnFoot foot = ref turnFeet[index];
        Vector3 radius = Vector3.ProjectOnPlane(feet[index].SampledFootPosition - center, up);
        float headingArc = Vector3.SignedAngle(foot.heading, foot.landingHeading, up);
        for (int sample = 1; sample < 10; sample++)
        {
            float t = sample * 0.1f;
            float travel = frontTravel.Evaluate(t);
            Vector3 point = FrontStepArc(foot.point, foot.landing, center, up, travel);
            float seconds = foot.duration * t;
            Quaternion undoYaw = Quaternion.AngleAxis(-foot.yawRate * seconds, up);
            Vector3 displacement = point - center;
            if (horse.IsMoving) displacement -= horse.transform.forward * (horse.horizontalSpeed * seconds);
            Vector3 step = Vector3.ProjectOnPlane(undoYaw * displacement, up) - radius;
            Vector3 heading = undoYaw * (Quaternion.AngleAxis(headingArc * travel, up) * foot.heading);
            float yaw = Vector3.SignedAngle(horse.transform.forward, heading, up);
            Vector3 leg = groundIK.FrontReachVector(index, up, Mathf.Clamp(yaw, -MaxSupportYaw, MaxSupportYaw), out float reach) + step;
            float height = frontLift.Evaluate(t);
            leg -= PredictRootShift(index, leg + up * (peak * height), reach);
            float horizontalSq = Vector3.ProjectOnPlane(leg, up).sqrMagnitude;
            float required = -Vector3.Dot(leg, up) - Mathf.Sqrt(Mathf.Max(0f, reach * reach - horizontalSq));
            peak = Mathf.Max(peak, required / Mathf.Max(0.001f, height));
            // At the height cap, lift earlier and descend later without overshooting it.
            if (required > turnStepHeight * height && turnStepHeight > 0f)
            {
                float bias = (required / turnStepHeight - height) / Mathf.Max(0.001f, height * (1f - height));
                foot.liftBias = Mathf.Max(foot.liftBias, Mathf.Clamp01(bias));
            }
        }
        return Mathf.Min(peak, turnStepHeight);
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

    private float SceneYawLag(int index, Vector3 up)
    {
        if (!feet[index].Leg3Transform) return float.NaN;
        Vector3 forward = feet[index].Leg3Transform.rotation * turnFeet[index].localForward;
        return Vector3.SignedAngle(Vector3.ProjectOnPlane(forward, up), horse.transform.forward, up);
    }

    private void RecordPeakCut(ref StepTrace trace, HorseFootPoseReader reader)
    {
        if (trace.id == 0 || !reader.DebugSnapshots.IsCreated) return;
        HorseFootPoseDebugSnapshot pose = reader.DebugSnapshots[0];
        trace.maxRootAngle = Mathf.Max(trace.maxRootAngle,
            Quaternion.Angle(Quaternion.identity, reader.AnimationJobLegRootRotationOffset));
        if (pose.turnReachCut <= trace.maxJobCut) return;
        trace.maxJobCut = pose.turnReachCut;
        trace.cutPose = reader.SampledPoseVersion;
        trace.cutProgress = pose.turnProgress;
        trace.cutLift = pose.turnLift;
        trace.cutRoot = pose.postCoreLeg1Position;
        trace.cutUpper = pose.preTwoBoneUpperLength;
        trace.cutLower = pose.preTwoBoneLowerLength;
        trace.cutPhase = float.NaN;
        trace.cutState = 0;
        Animator animator = horse.anim;
        if (!animator || !animator.isInitialized || animator.layerCount == 0) return;
        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
        trace.cutState = state.fullPathHash;
        trace.cutPhase = Mathf.Repeat(state.normalizedTime, 1f);
    }

    // Read the completed animation evaluation before another step can reuse the trace.
    private void ReadStepResults()
    {
        for (int i = 0; i < traces.Length; i++)
        {
            ref StepTrace trace = ref landings[i];
            HorseFootPoseReader reader = feet[i];
            if (!reader || !reader.HasSampledPose || !reader.FootTransform) continue;
            if (trace.pending) RecordPeakCut(ref trace, reader);
            else RecordPeakCut(ref traces[i], reader);
            if (!trace.pending || reader.SampledPoseVersion == trace.landingPose) continue;

            Vector3 scene = reader.FootTransform.position;
            Vector3 ahead = Vector3.Cross(trace.up, reader.SampledFootPosition - horse.transform.position).normalized;
            float reserve = Vector3.Dot(scene - reader.SampledFootPosition, ahead) * Mathf.Sign(trace.yawRate);
            string peak = trace.maxJobCut > 0f
                ? $"cutPose={trace.cutPose}, cutProgress={trace.cutProgress:F3}, cutLift={trace.cutLift:F4}, " +
                  $"cutRoot={trace.cutRoot:F3}, cutUpper={trace.cutUpper:F4}, cutLower={trace.cutLower:F4}, " +
                  $"cutState={trace.cutState}, cutPhase={trace.cutPhase:F4}"
                : "cutPose=n/a";
            Debug.Log($"[HorseTurnStep Land] id={trace.id}, foot={reader.name}, pose={reader.SampledPoseVersion}, " +
                $"swingSeconds={trace.supportStart - trace.startTime:F3}, sceneStride={Vector3.ProjectOnPlane(scene - trace.start, trace.up).magnitude:F4}, " +
                $"sceneReserveSigned={reserve:F4}, maxJobReachCut={trace.maxJobCut:F4}, maxRootAngle={trace.maxRootAngle:F2}, {peak}, " +
                $"retargetDelta={Vector3.ProjectOnPlane(trace.end - trace.planned, trace.up).magnitude:F4}, " +
                $"sceneEnd={scene:F3}, sceneYawLag={SceneYawLag(i, trace.up):F1}, yawLag={Vector3.SignedAngle(turnFeet[i].heading, horse.transform.forward, trace.up):F1}", this);
            trace.id = 0;
            trace.pending = false;
        }
    }

    private void BeginTurnStep(int leader, int direction, Vector3 up, Vector3 center, float limit, StepReason reason, bool entering = false)
    {
        ref TurnFoot moving = ref turnFeet[leader];
        ref StepTrace trace = ref traces[leader];
        float supportStart = trace.supportStart;
        trace = default;
        bool debug = groundIK.DebugOnFootIKTarget;
        bool turning = direction != 0;
        int insideFront = direction > 0 ? 1 : 0;
        moving.elapsed = 0f;
        moving.yawRate = entering ? horse.StationaryYawRate : horse.TurnYawRate;
        moving.duration = Mathf.Max(0.04f, leader >= 2 ? hindStepDuration :
            turning && leader == insideFront ? leadStepDuration : turnStepDuration);
        moving.landing = feet[leader].SampledFootPosition;
        moving.landingHeading = horse.transform.forward;
        if (turning)
        {
            Vector3 radius = Vector3.ProjectOnPlane(moving.landing - center, up);
            Quaternion yaw = Quaternion.AngleAxis(moving.yawRate * moving.duration, up);
            Vector3 atTouchdown = yaw * radius;
            moving.landing += atTouchdown - radius;
            if (horse.IsMoving && !entering)
                moving.landing += Vector3.ProjectOnPlane(horse.transform.forward, up) * (horse.horizontalSpeed * moving.duration);
            if (leader < 2)
            {
                // Rotate beyond touchdown by the time this hoof should remain ahead of the turn.
                float seconds = leader == insideFront ? leadStepReserveTime : followStepReserveTime;
                Quaternion advance = Quaternion.AngleAxis(moving.yawRate * Mathf.Max(0f, seconds), up);
                Vector3 offset = advance * atTouchdown - atTouchdown;
                moving.landing = PlanFrontLanding(leader, moving.landing, offset, yaw, center, up, limit);
            }
            else
            {
                Vector3 tangent = Vector3.Cross(up, atTouchdown).normalized * direction;
                float reserve = Mathf.Clamp(hindStepReserve, 0f, limit);
                Vector3 outward = yaw * horse.transform.right * (leader == 2 ? -1f : 1f);
                float inward = -Vector3.Dot(tangent, outward);
                if (inward > 0.001f)
                {
                    float room = Vector3.Dot(atTouchdown, outward) - HindClearance - 0.01f;
                    reserve = Mathf.Min(reserve, Mathf.Max(0f, room) / inward);
                }
                if (debug)
                {
                    trace.requested = hindStepReserve;
                    trace.driftCut = Mathf.Max(0f, hindStepReserve - limit);
                    trace.clearanceCut = Mathf.Min(hindStepReserve, limit) - reserve;
                }
                moving.landing += tangent * reserve;
                float trigger = Mathf.Min(hindStepTrigger, limit);
                float roomAtLanding = HindSupportRoom(5 - leader, center, up, trigger, out Vector3 relief);
                // Share the available clearance without moving the planted hoof more than 10 cm.
                float landingRoom = Mathf.Min(trigger, Vector3.Dot(atTouchdown + tangent * reserve, outward) - HindClearance);
                float buffer = Mathf.Clamp(landingRoom * 0.5f, 0f, HindSlideRadius);
                hindSupportSlide = relief * Mathf.Clamp(buffer - roomAtLanding, 0f, HindSlideRadius);
            }
            // Use the actual planned landing after spacing and reach restrictions.
            float lead = Vector3.SignedAngle(atTouchdown, Vector3.ProjectOnPlane(moving.landing - center, up), up);
            moving.landingHeading = Quaternion.AngleAxis(Mathf.Clamp(lead, -MaxSupportYaw, MaxSupportYaw), up)
                * (yaw * horse.transform.forward);
        }
        // Start the front arc at the solved hoof, even if IK clipped its support anchor.
        // GetStep projects onto the support plane so terrain IK still owns height.
        Vector3 sceneStart = leader < 2 || debug ? feet[leader].FootTransform.position : default;
        if (leader < 2)
            moving.point = sceneStart;

        // Scale lift once at takeoff so the shrinking distance never flattens a step mid-swing.
        float stride = Vector3.ProjectOnPlane(moving.landing - moving.point, up).magnitude;
        moving.liftBias = 0f;
        moving.peakLift = leader < 2
            ? turnStepHeight * Mathf.Clamp01(stride / (0.30f * rigScale))
            : Mathf.Min(turnStepHeight, rigScale * Mathf.Lerp(0.02f, 0.03f, stride / (0.50f * rigScale)));
        if (turning && leader < 2)
            moving.peakLift = PlanFrontLift(leader, center, up, moving.peakLift);
        moving.swinging = true;
        if (!debug) return;

        trace.id = ++stepId;
        trace.startTime = Time.fixedTime;
        trace.start = sceneStart;
        trace.planned = moving.landing;
        trace.up = up;
        float reserveAfterLimits = trace.requested + trace.widthChange - trace.driftCut - trace.reachCut - trace.clearanceCut;
        Debug.Log($"[HorseTurnStep Start] id={trace.id}, foot={feet[leader].name}, pose={feet[leader].SampledPoseVersion}, " +
            $"reason=[{reason}], yawRate={moving.yawRate:F1}, sceneYawLag={SceneYawLag(leader, up):F1}, yawLag={Vector3.SignedAngle(moving.heading, horse.transform.forward, up):F1}, " +
            $"supportSeconds={Time.fixedTime - supportStart:F3}, drift={moving.drift:F4}, otherDrift={turnFeet[leader ^ 1].drift:F4}, " +
            $"requestedReserve={trace.requested:F4}, widthDelta={trace.widthChange:F4}, driftCut={trace.driftCut:F4}, " +
            $"reachCut={trace.reachCut:F4}, clearanceCut={trace.clearanceCut:F4}, plannedReserve={reserveAfterLimits:F4}, " +
            $"plannedStride={stride:F4}, peakLift={moving.peakLift:F4}, liftBias={moving.liftBias:F3}, duration={moving.duration:F3}, plannedEnd={moving.landing:F3}", this);
    }
}
