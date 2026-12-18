using System.Collections.Generic;
using UnityEngine;

// Evaluated by HorseGroundFootIK once per sampled pose, never in a separate update.
[DisallowMultipleComponent]
[RequireComponent(typeof(Horse))]
public sealed class HorseLocomotionFootController : MonoBehaviour
{
    [SerializeField] private HorseFootContacts contacts;

    private readonly List<AnimatorClipInfo> clips = new List<AnimatorClipInfo>(4);

    private static readonly int GroundState = Animator.StringToHash("Base Layer.Ground");
    private bool backing;
    private readonly System.Random stepRandom = new System.Random();
    private int nextDiagonal;
    private float beatProgress;
    private int trailingHoof;
    private int delayTicks;
    private float landingBeat;
    private float beatScale = 1f, heaveScale = 1f;
    private float liftDelay, landingDelay;
    private readonly Vector3[] landings = new Vector3[4];
    private readonly Vector3[] landingHeadings = new Vector3[4];
    private readonly StepPlan[] plans = new StepPlan[4];
    internal HorseFootContacts ContactData => contacts;
    internal float PlannedYawRate { get; private set; }
    internal float Phase { get; private set; }
    // Normalized lateral transfer, heave and pitch, evaluated on the shared diagonal clock.
    internal Vector3 BackingMotion { get; private set; }
    internal float BackingSpeedLimit { get; private set; } = float.PositiveInfinity;
    internal static float BackingWeight(float signedSpeed) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 2.5f, -signedSpeed));
    internal float RunWeight { get; private set; }
    internal float WalkWeight { get; private set; }

    internal struct StepPlan
    {
        public bool valid, planted;
        public float progress;
        public Vector3 turnOffset;
        public bool backing;
        public Vector3 point, heading, localForward;
        public float lift;
        public float liftScale, peakShift, remainingSwing, swingHeight;
    }

    internal bool IsBacking => backing;
    internal Vector3 BackingLanding(int index) => landings[index];
    internal StepPlan ReadPlan(int index) => plans[index];

    internal static float TravelBlend(float forwardSpeed) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.1f, 0.5f, forwardSpeed));

    // Constant-turn integration in the KCC horizontal plane. Positive yaw turns forward to right.
    internal static Vector3 PredictPoint(Vector3 velocity, float radiansPerSecond, float seconds, Vector3 point)
    {
        float angle = radiansPerSecond * seconds;
        float sin = Mathf.Sin(angle), cos = Mathf.Cos(angle);
        float along = Mathf.Abs(angle) < 0.001f ? seconds : sin / radiansPerSecond;
        float across = Mathf.Abs(angle) < 0.001f ? seconds * angle * 0.5f : (1f - cos) / radiansPerSecond;
        return new Vector3(velocity.x * along + velocity.z * across + point.x * cos + point.z * sin,
            0f, velocity.z * along - velocity.x * across + point.z * cos - point.x * sin);
    }


    // Compare arcs in the same local frame. Forward travel is already in the animation.
    internal static Vector3 TurnDelta(Vector3 localVelocity, float yaw, float seconds, Vector3 stance)
    {
        return PredictPoint(localVelocity, yaw * Mathf.Deg2Rad, seconds, stance)
             - PredictPoint(localVelocity, 0f, seconds, stance);
    }

    private void PlanStep(int i, float mix, float period, Vector3 strideVelocity)
    {
        var walk = contacts.walkSupport[i];
        var run = contacts.runSupport[i];
        Vector3 stance = Vector3.Lerp(walk.position, run.position, mix);
        float strike = walk.strikePhase + Mathf.DeltaAngle(walk.strikePhase * 360f, run.strikePhase * 360f) * mix / 360f;
        float delay = Mathf.Lerp(walk.strikeToStance, run.strikeToStance, mix);
        float duty = Mathf.Lerp(walk.stanceSeconds / contacts.walk.cycleDuration,
            run.stanceSeconds / contacts.run.cycleDuration, mix);
        float elapsed = Mathf.Repeat(Phase - strike - delay, 1f);
        float lift = duty - delay;
        float touch = 1f - delay;
        ref StepPlan plan = ref plans[i];
        plan = default;
        plan.valid = true;
        plan.planted = elapsed <= lift || elapsed >= touch;
        plan.progress = Mathf.InverseLerp(lift, touch, elapsed);
        float t = Mathf.Lerp(walk.Flight(plan.progress), run.Flight(plan.progress), mix);
        // At strike the support centre is ahead in time, at lift-off it is behind.
        // Interpolate those two endpoints on the baked flight curve, not over a
        // whole world-space stride (which can span 25 m at 1x).
        float supportTime = elapsed <= lift ? -elapsed :
            elapsed >= touch ? 1f - elapsed : Mathf.Lerp(-lift, delay, t);
        // A mostly idle clip should not receive a full Walk-sized turn correction.
        plan.turnOffset = transform.rotation * TurnDelta(strideVelocity, PlannedYawRate, supportTime * period, stance)
            * Mathf.Clamp01(WalkWeight + RunWeight);
    }

    // Diagonals alternate. Only a swinging hoof can change its world-space anchor.
    // Test the planned extreme first, then intersect the corrected leg with the travel line.
    private static float ContactCapacity(Vector3 leg, Vector3 arm, Vector3 direction, float reach, float limit, float span)
    {
        Quaternion correction = HorseFootTarget.RootCorrection(arm, leg + direction * span, reach, limit);
        return Mathf.Min(span, HorseFootTarget.StepCapacity(leg + (arm - correction * arm), direction, reach));
    }

    // Metres from the unmodified hoof in the predicted touchdown frame.
    private static float LateralRoom(int i) => i < 2 ? 0.20f : 0.15f;
    private static Vector2 LongitudinalRoom(int i, float reach, float turnWeight)
    {
        // Negative Z is behind the natural stance. Keep the compact bounds for tight turns.
        Vector2 turning = i < 2 ? new Vector2(-0.25f, 0.20f) : new Vector2(-0.22f, 0.18f);
        return Vector2.Lerp(new Vector2(-reach, reach), turning, turnWeight);
    }

    private static Vector3 LimitBackingLanding(int i, Vector3 candidate, Vector3 centre, Quaternion orientation, Vector2 room)
    {
        Vector3 offset = Quaternion.Inverse(orientation) * (candidate - centre);
        offset.x = Mathf.Clamp(offset.x, -LateralRoom(i), LateralRoom(i));
        offset.z = Mathf.Clamp(offset.z, room.x, room.y);
        offset.y = 0f; // Grounding samples the height at this horizontal location.
        return centre + orientation * offset;
    }

    // The hoof rises before travel and finishes travel before descending.
    internal static float BackingArc(float t, float shift)
    {
        float arc = Mathf.Sin(Mathf.PI * (t + shift * 4f * t * (1f - t)));
        return arc * (1.5f - 0.5f * arc);
    }

    internal static float BackingTravel(float t) =>
        Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.12f, 0.88f, t));

    private void PlanBacking(HorseGroundFootIK ground, Horse horse, HorseFootPoseReader[] feet, float dt)
    {
        Vector3 up = transform.up;
        Vector3 velocity = horse.kcc ? transform.InverseTransformDirection(horse.kcc.Velocity)
            : Vector3.forward * horse.horizontalSpeed;
        velocity.y = 0f;
        float yaw = horse.TurnYawRate * Mathf.Deg2Rad;
        // Budget the full walk span even at low speed. Shortening it here feeds a
        // reduced speed limit back into an even shorter available stride.
        float stride = 0.95f * 0.5f * (Mathf.Abs(contacts.walkSupport[2].forwardDelta)
            + Mathf.Abs(contacts.walkSupport[3].forwardDelta));
        float reach = stride * 0.5f;
        // Reserve 12% of each beat for both diagonals to support the horse together.
        const float overlap = 0.12f;
        const float supportBeats = 1f + overlap;
        // Short steps need a quicker exchange on turns. Keep the KCC yaw unchanged.
        float reverseSpeed = Mathf.Max(0f, -velocity.z);
        const float straightLimit = 1.45f;
        const float cruiseBeat = 0.55f;
        float baseBeat = Mathf.Lerp(0.75f, cruiseBeat, Mathf.Clamp01(reverseSpeed / 1.3f));
        float turnDemand = 0f;
        for (int i = 0; i < 4; i++)
        {
            // The outer hoof must cover the lateral arc during stance, not the entire cycle.
            Vector3 local = transform.InverseTransformPoint(feet[i].SampledFootPosition);
            // Only steering narrows the stance. Sideways drift alone is not a turn.
            float lateralSpan = 2f * LateralRoom(i);
            turnDemand = Mathf.Max(turnDemand, Mathf.Abs(yaw * local.z) * supportBeats * cruiseBeat / lateralSpan);
            float lateralRate = Mathf.Abs(velocity.x + yaw * local.z);
            if (lateralRate > 0.001f)
            {
                float turnBeat = lateralSpan / (supportBeats * lateralRate);
                baseBeat = Mathf.Min(baseBeat, Mathf.Max(0.45f, turnBeat));
            }
        }
        float beat = landingBeat > 0f ? landingBeat : baseBeat * beatScale;
        float turnWeight = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(turnDemand));
        float speedLimit = straightLimit;
        Vector4 landingLead = Vector4.zero;
        Vector4 exitReach = Vector4.zero;
        Vector4 travelSpeed = Vector4.zero;
        for (int i = 0; i < 4; i++)
        {
            Vector3 local = transform.InverseTransformPoint(feet[i].SampledFootPosition);
            Vector3 turn = Vector3.Cross(Vector3.up * yaw, local);
            Vector2 room = LongitudinalRoom(i, reach, turnWeight);
            float longitudinalSpan = room.y - room.x;
            float reverseLimit = longitudinalSpan / (supportBeats * beat) + turn.z;
            speedLimit = Mathf.Min(speedLimit, Mathf.Max(0f, reverseLimit));
            Vector3 travel = velocity + turn;
            float rate = travel.magnitude;
            if (rate < 0.01f) continue;
            Vector3 direction = transform.TransformDirection(travel / rate);
            Vector3 leg = ground.FrontReachVector(i, up, 0f, out float length);
            if (length <= 0f) continue;
            leg += transform.right * (i % 2 == 0 ? -0.03f : 0.03f);
            Vector3 arm = feet[i].DebugSnapshots[0].rootArm;
            float startReach = ContactCapacity(leg, arm, direction, length, ground.BackingRootLimit, reach);
            float endReach = ContactCapacity(leg, arm, -direction, length, ground.BackingRootLimit, reach);
            // Reserve one simulation tick for interpolation and touchdown quantisation.
            float reserve = Mathf.Min(rate * dt, startReach * 0.5f);
            landingLead[i] = startReach - reserve;
            exitReach[i] = Mathf.Max(0f, endReach - rate * dt);
            travelSpeed[i] = rate;
            float span = landingLead[i] + exitReach[i];
            // Solve |angular velocity x hoof - reverseSpeed * forward| <= span / supportTime.
            float maxTravel = span / (supportBeats * beat);
            float maxReverse = turn.z + Mathf.Sqrt(Mathf.Max(0f, maxTravel * maxTravel - turn.x * turn.x));
            speedLimit = Mathf.Min(speedLimit, Mathf.Max(0f, maxReverse));
        }
        var turnSource = ground.ActiveTurn;
        if (turnSource && turnSource.FinishingTurn)
        {
            // Keep the reverse speed budget active while the turn completes its last swing.
            ResetContacts();
            BackingSpeedLimit = speedLimit;
            return;
        }
        BackingSpeedLimit = speedLimit;
        float liftWeight = TravelBlend(-horse.horizontalSpeed);
        bool inheritTurn = !backing && turnSource && turnSource.ReadyForBacking;
        if (!backing)
        {
            nextDiagonal = inheritTurn ? turnSource.FirstBackingDiagonal() : 0;
            beatProgress = 1f;
        }
        else beatProgress += dt / beat;

        int departing = -1;
        if (beatProgress >= 1f && (!backing ||
            (plans[0].planted && plans[1].planted && plans[2].planted && plans[3].planted)))
        {
            landingBeat = 0f;
            departing = nextDiagonal;
            nextDiagonal = 1 - nextDiagonal;
            // Carry leftover time across the tempo change, not a fraction of the old beat.
            float remainder = Mathf.Repeat(beatProgress, 1f) * beat;
            beatScale = 0.92f + 0.16f * (float)stepRandom.NextDouble();
            heaveScale = 0.90f + 0.20f * (float)stepRandom.NextDouble();
            beat = baseBeat * beatScale;
            beatProgress = remainder / beat;
        }
        float overlapTime = Mathf.Max(1f, Mathf.Round(beat * overlap / dt)) * dt;
        float swingWindow = Mathf.Max(dt, beat - overlapTime);
        if (departing >= 0)
        {
            // Pick the follower once per beat. Delay lift and landing independently.
            trailingHoof = stepRandom.Next(2) == 0 ? departing : 3 - departing;
            int maxTicks = Mathf.Min(Mathf.RoundToInt(0.06f / dt), Mathf.FloorToInt(swingWindow * 0.15f / dt));
            delayTicks = maxTicks > 0 ? stepRandom.Next(1, maxTicks + 1) : 0;
            liftDelay = delayTicks * dt;
            landingDelay = maxTicks > 0 ? stepRandom.Next(1, maxTicks + 1) * dt : 0f;
        }
        float firstLanding = Mathf.Min(swingWindow, beat - dt - landingDelay);
        if (beatProgress * beat >= firstLanding - dt) landingBeat = beat;
        Phase = (1 - nextDiagonal + Mathf.Clamp01(beatProgress)) * 0.5f;
        PlannedYawRate = horse.TurnYawRate;
        WalkWeight = RunWeight = 0f;
        for (int i = 0; i < plans.Length; i++)
        {
            ref StepPlan plan = ref plans[i];
            var reader = feet[i];
            if (!backing)
            {
                var previousTurn = inheritTurn ? turnSource.ReadTurnFoot(i) : default;
                plan = new StepPlan { valid = true, backing = true, planted = true,
                    point = inheritTurn ? previousTurn.point : reader.FootTransform.position,
                    heading = inheritTurn ? previousTurn.heading : transform.forward,
                    localForward = inheritTurn ? previousTurn.localForward :
                        Quaternion.Inverse(reader.SampledLeg3Rotation) * transform.forward };
            }
            bool follower = i == trailingHoof;
            bool start = departing == i || departing == 3 - i;
            if (follower && delayTicks > 0)
            {
                if (departing >= 0) continue;
                delayTicks--;
                if (delayTicks > 0) continue;
                start = true;
            }
            if (!start && plan.planted) continue;
            if (start)
            {
                plan.point = ground.BackingTakeoff(i, reader, plan.point);
                // Vary the lift curve once per hoof, keeping both contact times on the shared beat.
                plan.swingHeight = 0f;
                plan.liftScale = 0.90f + 0.20f * (float)stepRandom.NextDouble();
                plan.peakShift = 0.06f * (2f * (float)stepRandom.NextDouble() - 1f);
            }

            // Keep at least one all-planted tick even on the shortest beat.
            float takeoff = follower ? liftDelay : 0f;
            float swing = Mathf.Max(dt, firstLanding + (follower ? landingDelay : 0f) - takeoff);
            float stance = 2f * beat - swing;
            float previous = start ? 0f : plan.progress;
            float t = start ? 0f : Mathf.Clamp((beatProgress * beat - takeoff) / swing, previous, 1f);
            if (t > 0.99999f) t = 1f;
            // Freeze both footprint and heading before the leg descends. Late countersteering
            // belongs to the next step, not a correction against the moving animation root.
            if (t < 0.65f)
            {
                Vector3 localHoof = transform.InverseTransformPoint(reader.SampledFootPosition);
                float lead = 0.5f * stance;
                if (travelSpeed[i] > 0f)
                {
                    float latest = Mathf.Min(stance, landingLead[i] / travelSpeed[i]);
                    float earliest = Mathf.Max(0f, stance - exitReach[i] / travelSpeed[i]);
                    lead = Mathf.Min(latest, Mathf.Max(earliest, lead));
                }
                float remaining = (1f - t) * swing;
                float seconds = remaining + lead;
                Vector3 centre = transform.TransformPoint(PredictPoint(velocity, yaw, remaining, localHoof));
                Quaternion orientation = transform.rotation * Quaternion.AngleAxis(yaw * remaining * Mathf.Rad2Deg, Vector3.up);
                localHoof.x += i % 2 == 0 ? -0.03f : 0.03f;
                Vector3 goal = transform.TransformPoint(PredictPoint(velocity, yaw, seconds, localHoof));
                Vector2 room = LongitudinalRoom(i, reach, turnWeight);
                goal = LimitBackingLanding(i, goal, centre, orientation, room);
                Vector3 facing = Quaternion.AngleAxis(horse.TurnYawRate * seconds, up) * transform.forward;
                float retarget = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 0.65f, t));
                float span = room.y - room.x;
                // A reversal can move the entire feasible box in a single tick. Approach its
                // nearest edge gradually instead of snapping a partly completed swing across it.
                if (start) landings[i] = goal;
                else
                {
                    float advance = (t - previous) * retarget;
                    Vector3 candidate = Vector3.MoveTowards(landings[i], goal, span * advance);
                    Vector3 bounded = LimitBackingLanding(i, candidate, centre, orientation, room);
                    landings[i] = Vector3.MoveTowards(landings[i], bounded, 2f * span * advance);
                }
                landingHeadings[i] = start ? facing : Vector3.RotateTowards(landingHeadings[i], facing,
                    Mathf.PI * (t - previous) * retarget, 0f);
            }
            float blend = Mathf.InverseLerp(BackingTravel(previous), 1f, BackingTravel(t));
            plan.point = Vector3.Lerp(plan.point, landings[i], blend);
            plan.heading = Vector3.Slerp(plan.heading, landingHeadings[i], blend);
            plan.planted = t >= 1f;
            plan.progress = t;
            plan.remainingSwing = (1f - t) * swing;
            float height = i < 2 ? 0.24f : 0.20f;
            // Braking must not collapse an airborne hoof's arc.
            plan.swingHeight = Mathf.Max(plan.swingHeight, height * liftWeight * plan.liftScale);
            plan.lift = plan.planted ? 0f : plan.swingHeight * BackingArc(t, plan.peakShift);
        }
        // Shift toward the supporting foreleg before the opposite diagonal lifts.
        float cycle = Phase * 2f * Mathf.PI;
        float step = 2f * cycle - Mathf.PI * swingWindow / beat;
        BackingMotion = new Vector3(Mathf.Sin(cycle + 0.45f), heaveScale * Mathf.Cos(step), Mathf.Sin(step))
            * BackingWeight(horse.horizontalSpeed);
        backing = true;
    }

    private void OnDisable() => ResetContacts();

    internal void ResetContacts()
    {
        backing = false;
        BackingSpeedLimit = float.PositiveInfinity;
        BackingMotion = Vector3.zero;
        beatScale = heaveScale = 1f;
        delayTicks = 0;
        landingBeat = 0f;
        Phase = RunWeight = WalkWeight = PlannedYawRate = 0f;
        System.Array.Clear(plans, 0, plans.Length);
    }

    internal void Advance(HorseGroundFootIK ground, Horse horse, HorseFootPoseReader[] feet, bool allowed, float dt)
    {
        Animator animator = horse ? horse.anim : null;
        if (!allowed || !contacts || !animator || !horse.IsStableGrounded || Mathf.Abs(horse.horizontalSpeed) <= 0.1f ||
            dt <= 0f || !animator.isInitialized || animator.layerCount == 0 || animator.IsInTransition(0) ||
            contacts.walkSupport?.Length != 4 || contacts.runSupport?.Length != 4 ||
            contacts.walk.cycleDuration <= 0f || contacts.run.cycleDuration <= 0f)
        {
            ResetContacts();
            return;
        }
        AnimatorStateInfo state = animator.GetCurrentAnimatorStateInfo(0);
        if (state.fullPathHash != GroundState || state.length <= 0f)
        {
            ResetContacts();
            return;
        }

        if (horse.horizontalSpeed < 0f && animator.speed > 0f)
        {
            if (feet == null || feet.Length < 4) { ResetContacts(); return; }
            for (int i = 0; i < 4; i++)
                if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform)
                {
                    ResetContacts();
                    return;
                }
            PlanBacking(ground, horse, feet, dt);
            return;
        }
        if (backing) ResetContacts();
        animator.GetCurrentAnimatorClipInfo(0, clips);
        WalkWeight = RunWeight = 0f;
        foreach (var info in clips)
        {
            if (info.clip == contacts.walk.clip) WalkWeight += info.weight;
            else if (info.clip == contacts.run.clip) RunWeight += info.weight;
        }


        float gait = WalkWeight + RunWeight;
        if (animator.speed <= 0f) { ResetContacts(); return; }
        // Predict the next AnimatePhysics sample without changing the clip tempo.
        float period = state.length / animator.speed;
        if (!(period > 0f) || float.IsInfinity(period)) { ResetContacts(); return; }
        Phase = Mathf.Repeat(state.normalizedTime + dt / period, 1f);
        if (gait < 0.001f) { ResetContacts(); return; }
        // Keep sampling each hoof's current phase while the turn correction fades.
        bool steering = Mathf.Abs(horse.TurnYawRate) >= 0.001f;
        if (steering || PlannedYawRate != 0f)
            PlannedYawRate = Mathf.Lerp(PlannedYawRate, steering ? horse.TurnYawRate : 0f,
                1f - Mathf.Exp(-10f * dt));
        if (!steering && Mathf.Abs(PlannedYawRate) < 0.001f)
        {
            if (plans[0].valid || plans[2].valid) System.Array.Clear(plans, 0, plans.Length);
            PlannedYawRate = 0f;
            return;
        }
        float mix = RunWeight / gait;
        Vector3 local = horse.kcc ? transform.InverseTransformDirection(horse.kcc.Velocity)
            : Vector3.forward * horse.horizontalSpeed;
        local.y = 0f;
        Vector3 strideVelocity = Vector3.ClampMagnitude(local,
            Mathf.Lerp(contacts.walk.CycleSpeed, contacts.run.CycleSpeed, mix));
        for (int i = 0; i < plans.Length; i++)
            PlanStep(i, mix, period, strideVelocity);
    }
}
