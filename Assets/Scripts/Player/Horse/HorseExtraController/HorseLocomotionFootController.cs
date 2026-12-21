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
    private readonly float[] frontWidth = new float[2];
    private readonly Vector3[] swingOrigin = new Vector3[4];
    private readonly Vector3[] rearVelocity = new Vector3[2];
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
        public bool valid, planted, earlyLift;
        public float progress, swingClock, releaseFraction, clearanceLift;
        public Vector3 turnOffset;
        public bool backing;
        public Vector3 point, heading, localForward;
        public float lift;
        public float liftScale, peakShift, remainingSwing, swingHeight;
    }

    internal bool HasDiagonalPlan => backing;
    private float forwardTime = float.PositiveInfinity;

    private struct LaunchFoot
    {
        public int sequence;
        public Vector3 start, localRest, landing;
        public float next, duration, incomingLift, release;
    }
    private readonly LaunchFoot[] launch = new LaunchFoot[4];
    private float firstStrike;
    private bool leavingTurn;
    private int launchSequence;
    private float launchAcceleration, previousForwardSpeed;

    // One swing per hoof. Use Walk's strike order without restarting the Animator.
    internal float LaunchStep(int index, Horse horse, Vector3 actual, Vector3 animated,
        float lift, float dt, out Vector3 point, out float clearance)
    {
        point = actual;
        clearance = 0f;
        if (forwardTime <= 0f || forwardTime >= 1.2f || dt <= 0f || launchSequence == 0 ||
            !contacts || contacts.walkSupport?.Length != 4) return 0f;
        ref LaunchFoot foot = ref launch[index];
        if (foot.sequence != launchSequence)
        {
            float phase = Mathf.Repeat(contacts.walkSupport[index].strikePhase - firstStrike, 1f);
            bool airborne = lift > .005f;
            foot = new LaunchFoot {
                sequence = launchSequence, start = actual, landing = animated, incomingLift = lift,
                localRest = horse.transform.InverseTransformPoint(animated),
                next = airborne ? 0f : leavingTurn ? .14f + (index < 2 ? .08f : 0f) : phase * .54f,
                duration = airborne ? .38f : .42f
            };
        }
        float elapsed = forwardTime - foot.next;
        if (elapsed <= 0f) { point = foot.start; return 1f; }
        float t = Mathf.Clamp01(elapsed / foot.duration);
        float travel = BackingTravel(t);
        if (t < .9f)
        {
            float remaining = foot.duration - elapsed;
            float speed = horse.horizontalSpeed;
            float lead = Mathf.Min(.32f * rigScale, (speed + launchAcceleration * remaining) * .11f);
            float distance = speed * remaining + .5f * launchAcceleration * remaining * remaining;
            Vector3 goal = horse.transform.TransformPoint(foot.localRest)
                         + horse.transform.forward * (distance + lead);
            float track = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.5f, .9f, t));
            foot.landing = Vector3.Lerp(foot.landing, goal, track);
        }
        point = Vector3.Lerp(foot.start, foot.landing, travel);
        clearance = foot.incomingLift > .005f
            ? foot.incomingLift * (1f - travel)
            : .14f * rigScale * BackingArc(t, 0f);
        // Release once, starting in late swing if Walk is already lifting this hoof.
        if (t >= .7f && foot.release == 0f)
            foot.release = foot.incomingLift > .005f ? foot.duration + .18f
                : Mathf.Lerp(.7f, 1.15f, contacts.walk.Sample(index, Phase)) * foot.duration;
        if (foot.release == 0f) return 1f;
        return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(foot.release, foot.release + .36f, elapsed));
    }

    internal float StartSupport(int index)
    {
        if (forwardTime <= 0f || !contacts) return 0f;
        if (forwardTime >= contacts.walk.cycleDuration) return 0f;
        return contacts.walk.Sample(index, Phase) * (1f - Mathf.Clamp01(RunWeight));
    }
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
        Vector3 stance = Vector3.Lerp(walk.position, run.position, mix) * rigScale;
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
    // Baked contact positions and procedural spans use the original rig's units.
    private float rigScale = 1f;
    private float LateralRoom(int i) => (i < 2 ? 0.20f : 0.15f) * rigScale;
    private Vector2 LongitudinalRoom(int i, float reach, float turnWeight)
    {
        // Negative Z is behind the natural stance. Keep the compact bounds for tight turns.
        Vector2 turning = i < 2 ? new Vector2(-0.25f, 0.20f) : new Vector2(-0.22f, 0.18f);
        return Vector2.Lerp(new Vector2(-reach, reach), turning * rigScale, turnWeight);
    }

    private float HoofClearance => .10f * rigScale;
    private float ReleaseClearance => HoofClearance * .75f;
    private float RearInwardRoom(float x) => Mathf.Clamp(Mathf.Abs(x) - HoofClearance, 0f, LateralRoom(2));

    private void GuardSwings(int leftIndex)
    {
        Vector3 right = transform.right;
        for (int i = leftIndex; i < leftIndex + 2; i++)
        {
            ref StepPlan foot = ref plans[i];
            if (foot.planted) continue;
            Vector3 outward = i == leftIndex ? -right : right;
            // A locked hoof may already be inside the moving centreline at lift-off.
            // Start at its real world contact and recover over the rising part of the arc.
            float start = Vector3.Dot(swingOrigin[i] - transform.position, outward);
            float recover = Mathf.SmoothStep(0f, 1f, foot.swingClock / .20f);
            // During a low release, move only as far as the centreline and pair
            // clearance require. Recover full width once the stride starts.
            float clearance = foot.earlyLift ? ReleaseClearance : HoofClearance;
            float limit = Mathf.Lerp(Mathf.Min(start, clearance), clearance, recover);
            float deficit = limit - Vector3.Dot(foot.point - transform.position, outward);
            if (deficit > 0f) foot.point += outward * deficit;
        }

        // Resolve the pair once, after both trajectories are known. During overlap
        // let the airborne hoof yield before moving a hoof just leaving the ground.
        ref StepPlan left = ref plans[leftIndex];
        ref StepPlan rightFoot = ref plans[leftIndex + 1];
        float gap = Vector3.Dot(rightFoot.point - left.point, right);
        float missing = 2f * HoofClearance - gap;
        if (missing > 0f && (!left.planted || !rightFoot.planted))
        {
            float share = left.planted ? 0f : rightFoot.planted ? 1f :
                left.progress / Mathf.Max(.0001f, left.progress + rightFoot.progress);
            left.point -= right * (missing * share);
            rightFoot.point += right * (missing * (1f - share));
        }

        for (int i = leftIndex; i < leftIndex + 2; i++)
        {
            ref StepPlan foot = ref plans[i];
            if (foot.planted || foot.progress < 1f) continue;
            landings[i] = foot.point;
            if (i >= 2) rearVelocity[i - 2] = Vector3.zero;
            foot.earlyLift = false;
            foot.planted = true;
        }
    }

    private Vector3 LimitBackingLanding(int i, Vector3 candidate, Vector3 centre, Quaternion orientation, Vector2 room,
        Vector3 hoof, Vector3 velocity, float yaw, float stance)
    {
        Vector3 offset = Quaternion.Inverse(orientation) * (candidate - centre);
        offset.z = Mathf.Clamp(offset.z, room.x, room.y);
        float outer = LateralRoom(i);
        if (i >= 2 && Mathf.Abs(yaw) > .001f)
        {
            // A planted hoof is fixed in world space. Express it in the body frame
            // at lift-off and intersect both lateral ranges before committing it.
            float side = i == 2 ? -1f : 1f;
            float inner = -RearInwardRoom(hoof.x);
            Vector3 end = PredictPoint(velocity, yaw, -stance, hoof + Vector3.forward * offset.z);
            float drift = side * (end.x - hoof.x);
            float cos = Mathf.Max(.01f, Mathf.Cos(yaw * stance));
            float low = Mathf.Clamp((inner - drift) / cos, inner, outer);
            float high = Mathf.Clamp((outer - drift) / cos, inner, outer);
            offset.x = side * Mathf.Clamp(side * offset.x, low, high);
        }
        else offset.x = Mathf.Clamp(offset.x, -outer, outer);
        offset.y = 0f; // Grounding samples the height at this horizontal location.
        return centre + orientation * offset;
    }

    // Start and finish at rest on both axes. Keep the peak timing variation.
    internal static float BackingArc(float t, float shift)
    {
        float phase = t + shift * 4f * t * (1f - t);
        float arc = 4f * phase * (1f - phase);
        return arc * arc;
    }

    internal static float BackingTravel(float t) => Mathf.SmoothStep(0f, 1f, t);

    private void PlanDiagonalSteps(HorseGroundFootIK ground, Horse horse, HorseFootPoseReader[] feet, float dt, bool pivot)
    {
        Vector3 up = transform.up;
        Vector3 velocity = horse.kcc ? transform.InverseTransformDirection(horse.kcc.Velocity)
            : Vector3.forward * horse.horizontalSpeed;
        velocity.y = 0f;
        if (pivot) velocity = Vector3.zero;
        float yaw = horse.TurnYawRate * Mathf.Deg2Rad;
        // Budget the full walk span even at low speed. Shortening it here feeds a
        // reduced speed limit back into an even shorter available stride.
        float stride = rigScale * 0.95f * 0.5f * (Mathf.Abs(contacts.walkSupport[2].forwardDelta)
            + Mathf.Abs(contacts.walkSupport[3].forwardDelta));
        float reach = stride * 0.5f;
        // Reserve 12% of each beat for both diagonals to support the horse together.
        const float overlap = 0.12f;
        const float supportBeats = 1f + overlap;
        // Short steps need a quicker exchange on turns. Keep the KCC yaw unchanged.
        float reverseSpeed = Mathf.Max(0f, -velocity.z);
        float straightLimit = 1.45f * rigScale;
        const float cruiseBeat = 0.55f;
        float baseBeat = Mathf.Lerp(0.75f, cruiseBeat, Mathf.Clamp01(reverseSpeed / (1.3f * rigScale)));
        float turnDemand = 0f;
        float rearBeatLimit = float.PositiveInfinity;
        for (int i = 0; i < 4; i++)
        {
            // The outer hoof must cover the lateral arc during stance, not the entire cycle.
            Vector3 local = transform.InverseTransformPoint(feet[i].SampledFootPosition);
            // Only steering narrows the stance. Sideways drift alone is not a turn.
            float lateralSpan = i < 2 ? 2f * LateralRoom(i) : LateralRoom(i) + RearInwardRoom(local.x);
            turnDemand = Mathf.Max(turnDemand, Mathf.Abs(yaw * local.z) * supportBeats * cruiseBeat / lateralSpan);
            float lateralRate = Mathf.Abs(velocity.x + yaw * local.z);
            if (lateralRate > 0.001f)
            {
                float turnBeat = lateralSpan / (supportBeats * lateralRate);
                baseBeat = Mathf.Min(baseBeat, Mathf.Max(.45f, turnBeat));
                if (i >= 2 && Mathf.Abs(yaw) > .001f)
                {
                    // A rear hoof lands behind neutral, increasing its turning radius.
                    // Leave one tick for contact and keep random timing inside this budget.
                    float rate = lateralRate + Mathf.Abs(yaw) * .12f * rigScale;
                    rearBeatLimit = Mathf.Min(rearBeatLimit, Mathf.Max(.26f, (lateralSpan / rate - dt) / supportBeats));
                }
            }
        }
        // The rear support budget limits time on the ground, not the whole diagonal's tempo.
        // On tight turns let the front land first and the rear finish across the exchange.
        float cadenceLimit = Mathf.Max(.38f, rearBeatLimit);
        float beat = landingBeat > 0f ? landingBeat : Mathf.Min(baseBeat * beatScale, cadenceLimit);
        float supportTime = supportBeats * Mathf.Min(beat, rearBeatLimit);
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
            float reverseLimit = longitudinalSpan / supportTime + turn.z;
            speedLimit = Mathf.Min(speedLimit, Mathf.Max(0f, reverseLimit));
            Vector3 travel = velocity + turn;
            float rate = travel.magnitude;
            if (rate < 0.01f) continue;
            Vector3 direction = transform.TransformDirection(travel / rate);
            Vector3 leg = ground.FrontReachVector(i, up, 0f, out float length);
            if (length <= 0f) continue;
            leg += transform.right * ((i % 2 == 0 ? -0.03f : 0.03f) * rigScale);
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
            float maxTravel = span / supportTime;
            float maxReverse = turn.z + Mathf.Sqrt(Mathf.Max(0f, maxTravel * maxTravel - turn.x * turn.x));
            speedLimit = Mathf.Min(speedLimit, Mathf.Max(0f, maxReverse));
        }
        var turnSource = ground.ActiveTurn;
        if (turnSource && turnSource.FinishingTurn)
        {
            // Keep the reverse speed budget active while the turn completes its last swing.
            ResetContacts();
            if (!pivot) BackingSpeedLimit = speedLimit;
            return;
        }
        BackingSpeedLimit = pivot ? float.PositiveInfinity : speedLimit;
        float liftWeight = pivot ? Mathf.Clamp01(Mathf.Abs(horse.TurnYawRate) / 25f)
            : TravelBlend(-horse.horizontalSpeed / rigScale);
        bool inheritTurn = !backing && turnSource && turnSource.ReadyForBacking;
        if (!backing)
        {
            nextDiagonal = inheritTurn ? turnSource.FirstBackingDiagonal() : yaw > 0f ? 1 : 0;
            beatProgress = 1f;
        }
        else beatProgress += dt / beat;

        int departing = -1;
        if (beatProgress >= 1f && (!backing ||
            (plans[0].planted && plans[1].planted && (plans[3 - nextDiagonal].planted || plans[3 - nextDiagonal].earlyLift))))
        {
            landingBeat = 0f;
            departing = nextDiagonal;
            nextDiagonal = 1 - nextDiagonal;
            // Carry leftover time across the tempo change, not a fraction of the old beat.
            float remainder = Mathf.Repeat(beatProgress, 1f) * beat;
            beatScale = 0.92f + 0.16f * (float)stepRandom.NextDouble();
            heaveScale = 0.90f + 0.20f * (float)stepRandom.NextDouble();
            beat = Mathf.Min(baseBeat * beatScale, cadenceLimit);
            beatProgress = remainder / beat;
        }
        float overlapTime = Mathf.Max(1f, Mathf.Round(beat * overlap / dt)) * dt;
        if (beat > rearBeatLimit) overlapTime = dt;
        float swingWindow = Mathf.Max(dt, beat - overlapTime);
        if (departing >= 0)
        {
            // Pick the follower once per beat. Delay lift and landing independently.
            trailingHoof = stepRandom.Next(2) == 0 ? departing : 3 - departing;
            int maxTicks = Mathf.Min(Mathf.RoundToInt(0.06f / dt), Mathf.FloorToInt(swingWindow * 0.15f / dt));
            if (beat >= rearBeatLimit) maxTicks = 0;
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
            bool delayed = follower && !plan.earlyLift && delayTicks > 0;
            if (delayed) start = departing < 0 && --delayTicks == 0;
            // Release an endangered support for low lateral clearance only.
            // The actual diagonal exchange still starts the full stride.
            if (i >= 2 && !start && plan.planted)
            {
                Vector3 local = transform.InverseTransformPoint(plan.point);
                float side = i == 2 ? -1f : 1f;
                float inward = side * (velocity.x + yaw * local.z);
                if (inward > 0f && side * local.x < ReleaseClearance + inward * dt)
                {
                    if (delayed) delayTicks = 0;
                    swingOrigin[i] = plan.point = ground.BackingTakeoff(i, reader, plan.point);
                    plan.earlyLift = true;
                    plan.planted = false;
                    plan.swingClock = plan.peakShift = plan.lift = 0f;
                }
            }
            if (!start && plan.planted) continue;
            if (!start && plan.earlyLift)
            {
                plan.swingClock = Mathf.Min(1f, plan.swingClock + dt / beat);
                plan.lift = plan.swingHeight = .02f * rigScale * Mathf.SmoothStep(0f, 1f, plan.swingClock / .16f);
                // If steering stops here, settle this short lift at its current point.
                plan.progress = .5f;
                plan.remainingSwing = .1f;
                continue;
            }
            if (start)
            {
                plan.clearanceLift = plan.earlyLift ? plan.lift : 0f;
                plan.earlyLift = false;
                plan.point = ground.BackingTakeoff(i, reader, plan.point);
                swingOrigin[i] = plan.point;
                if (i >= 2) rearVelocity[i - 2] = Vector3.zero;
                // Vary the lift curve once per hoof, keeping both contact times on the shared beat.
                plan.liftScale = 0.90f + 0.20f * (float)stepRandom.NextDouble();
                plan.peakShift = 0.06f * (2f * (float)stepRandom.NextDouble() - 1f);
            }

            // Both fronts are planted for at least one tick before the next pair starts.
            float takeoff = follower ? liftDelay : 0f;
            float swing = Mathf.Max(dt, firstLanding + (follower ? landingDelay : 0f) - takeoff);
            if (i >= 2 && beat > rearBeatLimit)
                swing = Mathf.Max(swing, 2f * beat - supportBeats * rearBeatLimit);
            float stance = 2f * beat - swing;
            // A rear hoof may need to yield laterally before its diagonal steps.
            // Keep the main lift and stride in its own beat, including on early release.
            if (start) plan.releaseFraction = i < 2 ? 0f : Mathf.Clamp01((swing - beat - .06f) / swing);
            float previous = start ? 0f : plan.progress;
            float clock = start ? 0f : plan.swingClock;
            // Integrate both pairs so a change of tempo cannot skip part of a swing.
            // The preceding rear hoof completes its descent on its own clock.
            if (!start && i == 3 - nextDiagonal && clock < 1f)
                swing = plan.remainingSwing / (1f - clock);
            plan.swingClock = start ? 0f : Mathf.Min(1f, clock + dt / Mathf.Max(dt, swing));
            float t = Mathf.InverseLerp(plan.releaseFraction, 1f, plan.swingClock);
            if (t > 0.99999f) t = 1f;
            // Rear swings can span a reversal. Keep tracking them through descent.
            if (i >= 2 || t < 0.65f)
            {
                Vector3 localHoof = transform.InverseTransformPoint(reader.SampledFootPosition);
                float lead = 0.5f * stance;
                if (travelSpeed[i] > 0f)
                {
                    float latest = Mathf.Min(stance, landingLead[i] / travelSpeed[i]);
                    float earliest = Mathf.Max(0f, stance - exitReach[i] / travelSpeed[i]);
                    lead = Mathf.Min(latest, Mathf.Max(earliest, lead));
                }
                float remaining = (1f - plan.swingClock) * swing;
                float seconds = remaining + lead;
                Vector3 centre = transform.TransformPoint(PredictPoint(velocity, yaw, remaining, localHoof));
                Quaternion orientation = transform.rotation * Quaternion.AngleAxis(yaw * remaining * Mathf.Rad2Deg, Vector3.up);
                Vector3 stancePoint = localHoof;
                stancePoint.x += (i % 2 == 0 ? -0.03f : 0.03f) * rigScale;
                Vector3 goal = transform.TransformPoint(PredictPoint(velocity, yaw, seconds, stancePoint));
                Vector2 room = LongitudinalRoom(i, reach, turnWeight);
                goal = LimitBackingLanding(i, goal, centre, orientation, room, localHoof, velocity, yaw, stance);
                Vector3 facing = Quaternion.AngleAxis(horse.TurnYawRate * seconds, up) * transform.forward;
                float retarget = 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.35f, 0.65f, t));
                float span = room.y - room.x;
                if (i >= 2)
                {
                    ref Vector3 tracking = ref rearVelocity[i - 2];
                    // Reduce the extrapolation horizon while the hoof is far from touchdown.
                    float look = Mathf.Min(.12f, remaining);
                    Vector3 near = transform.TransformPoint(PredictPoint(velocity, yaw, look, localHoof));
                    Vector3 nearRight = Quaternion.AngleAxis(yaw * look * Mathf.Rad2Deg, up) * transform.right;
                    float lateral = Vector3.Dot(goal - near, nearRight);
                    goal += nearRight * (Mathf.Clamp(lateral, -LateralRoom(i), LateralRoom(i)) - lateral);
                    if (start) landings[i] = goal;
                    else
                    {
                        Vector3 updated = Vector3.SmoothDamp(landings[i], goal, ref tracking, .09f, 4f * rigScale, dt);
                        landings[i] = Vector3.Lerp(landings[i], updated, 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(.45f, .96f, t)));
                    }
                }
                else if (start) landings[i] = goal;
                else
                {
                    float advance = (t - previous) * retarget;
                    Vector3 candidate = Vector3.MoveTowards(landings[i], goal, span * advance);
                    Vector3 bounded = LimitBackingLanding(i, candidate, centre, orientation, room, localHoof, velocity, yaw, stance);
                    landings[i] = Vector3.MoveTowards(landings[i], bounded, 2f * span * advance);
                }
                landingHeadings[i] = start ? facing : Vector3.RotateTowards(landingHeadings[i], facing,
                    Mathf.PI * (t - previous) * retarget, 0f);
            }

            float blend = Mathf.InverseLerp(BackingTravel(previous), 1f, BackingTravel(t));
            // Keep longitudinal timing, but reserve room on either side for a
            // reversal during stance. Only swing targets may change lateral position.
            if (i < 2)
            {
                Vector3 outward = i == 0 ? -transform.right : transform.right;
                Vector3 local = transform.InverseTransformPoint(reader.SampledFootPosition);
                float width = Mathf.Abs(local.x) + (.03f + .06f * turnWeight) * rigScale;
                float reserve = Mathf.Clamp(HoofClearance + Mathf.Abs(yaw * local.z) * (stance + 2f * dt),
                    width, Mathf.Abs(local.x) + LateralRoom(i));
                frontWidth[i] = start ? reserve : Mathf.MoveTowards(frontWidth[i], reserve, .55f * rigScale * dt);
                float lateral = Vector3.Dot(landings[i] - transform.position, outward);
                landings[i] += outward * (frontWidth[i] - lateral);
            }
            plan.point = Vector3.Lerp(plan.point, BackingLanding(i), blend);
            plan.heading = Vector3.Slerp(plan.heading, landingHeadings[i], blend);
            plan.planted = false;
            plan.progress = t;
            plan.remainingSwing = (1f - plan.swingClock) * swing;
            float height = (i < 2 ? 0.24f : 0.20f) * rigScale;
            // Braking must not collapse an airborne hoof's arc.
            float peak = height * liftWeight * plan.liftScale;
            if (start) plan.swingHeight = peak;
            else if (peak > plan.swingHeight)
                plan.swingHeight = Mathf.MoveTowards(plan.swingHeight, peak, height * dt / .18f);
            plan.lift = t >= 1f ? 0f : plan.swingHeight * BackingArc(t, plan.peakShift);
            if (plan.clearanceLift > 0f)
                plan.lift += plan.clearanceLift * (1f - Mathf.SmoothStep(0f, 1f, t * 4f));
        }
        GuardSwings(0);
        GuardSwings(2);
        // Shift toward the supporting foreleg before the opposite diagonal lifts.
        float cycle = Phase * 2f * Mathf.PI;
        float step = 2f * cycle - Mathf.PI * swingWindow / beat;
        BackingMotion = new Vector3(Mathf.Sin(cycle + 0.45f), heaveScale * Mathf.Cos(step), Mathf.Sin(step))
            * BackingWeight(horse.horizontalSpeed / rigScale);
        backing = true;
    }

    private void OnDisable() => ResetContacts();

    internal void ResetContacts()
    {
        rearVelocity[0] = rearVelocity[1] = Vector3.zero;
        backing = false;
        BackingSpeedLimit = float.PositiveInfinity;
        BackingMotion = Vector3.zero;
        beatScale = heaveScale = 1f;
        delayTicks = 0;
        landingBeat = 0f;
        Phase = RunWeight = WalkWeight = PlannedYawRate = 0f;
        System.Array.Clear(plans, 0, plans.Length);
    }

    internal bool TryGroundState(Animator animator, out AnimatorStateInfo state)
    {
        state = default;
        if (!contacts || !animator || !animator.isInitialized || animator.layerCount == 0 ||
            animator.IsInTransition(0) || animator.speed <= 0f ||
            contacts.walkSupport?.Length != 4 || contacts.runSupport?.Length != 4 ||
            contacts.walk.cycleDuration <= 0f || contacts.run.cycleDuration <= 0f) return false;
        state = animator.GetCurrentAnimatorStateInfo(0);
        return state.fullPathHash == GroundState && state.length > 0f;
    }

    internal void Advance(HorseGroundFootIK ground, Horse horse, HorseFootPoseReader[] feet, bool allowed, float dt)
    {
        Animator animator = horse ? horse.anim : null;
        rigScale = horse ? horse.RigScale : 1f;
        // Only a grounded stop or reverse arms the next launch, never a landing
        // or an animator transition while already moving forward.
        if (!allowed || !horse || !horse.IsStableGrounded) forwardTime = float.PositiveInfinity;
        else if (horse.horizontalSpeed <= .1f) forwardTime = 0f;
        else forwardTime += dt;
        float speedNow = horse ? Mathf.Max(0f, horse.horizontalSpeed) : 0f;
        launchAcceleration = dt > 0f ? Mathf.Clamp((speedNow - previousForwardSpeed) / dt, 0f, 6f) : 0f;
        previousForwardSpeed = speedNow;
        bool pivot = ground.ActiveTurn && ground.ActiveTurn.DiagonalPivot;
        // AdvanceTurn has already checked the animator for an in-place pivot this pose.
        AnimatorStateInfo state = default;
        if (!allowed || !horse || !horse.IsStableGrounded || dt <= 0f ||
            (!pivot && (!horse.IsMoving || !TryGroundState(animator, out state))))
        {
            if (forwardTime > 0f) forwardTime = float.PositiveInfinity;
            ResetContacts();
            return;
        }

        if (pivot || horse.horizontalSpeed < 0f)
        {
            if (feet == null || feet.Length < 4) { ResetContacts(); return; }
            for (int i = 0; i < 4; i++)
                if (!feet[i] || !feet[i].HasSampledPose || !feet[i].FootTransform)
                {
                    ResetContacts();
                    return;
                }
            PlanDiagonalSteps(ground, horse, feet, dt, pivot);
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
        // Predict the next AnimatePhysics sample without changing the clip tempo.
        float period = state.length / animator.speed;
        if (!(period > 0f) || float.IsInfinity(period)) { forwardTime = float.PositiveInfinity; ResetContacts(); return; }
        Phase = Mathf.Repeat(state.normalizedTime + dt / period, 1f);
        if (forwardTime > 0f && forwardTime <= dt)
        {
            launchSequence++;
            leavingTurn = false;
            float nearest = float.PositiveInfinity;
            float highest = .005f;
            for (int i = 0; i < 4; i++)
            {
                float strike = contacts.walkSupport[i].strikePhase;
                float delay = Mathf.Repeat(strike - Phase, 1f);
                if (delay < nearest && highest <= .005f)
                {
                    nearest = delay;
                    firstStrike = strike;
                }
                if (!ground.ActiveTurn) continue;
                ground.ActiveTurn.GetStep(i, Vector3.zero, Vector3.up, out var outgoing, out _);
                if (outgoing.lift <= highest) continue;
                highest = outgoing.lift;
                leavingTurn = true;
                firstStrike = strike;
            }
        }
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
            Mathf.Lerp(contacts.walk.CycleSpeed, contacts.run.CycleSpeed, mix) * rigScale);
        for (int i = 0; i < plans.Length; i++)
            PlanStep(i, mix, period, strideVelocity);
    }
}
