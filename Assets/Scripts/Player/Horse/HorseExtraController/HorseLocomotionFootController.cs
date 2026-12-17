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
    private static readonly int GroundSpeed = Animator.StringToHash("GroundSpeed");
    private readonly StepPlan[] plans = new StepPlan[4];
    internal HorseFootContacts ContactData => contacts;
    internal float PlannedYawRate { get; private set; }
    internal float Phase { get; private set; }
    internal float RunWeight { get; private set; }
    internal float WalkWeight { get; private set; }

    internal struct StepPlan
    {
        public bool valid, planted;
        public float progress;
        public Vector3 turnOffset;
        public Vector3 reverseLocal;
        public float reverseWeight;
    }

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

    // WalkBackward front swings start near phases 0 (LF) and 0.5 (RF).
    // Pair each hind hoof with the opposite front hoof in a short backing step.
    private StepPlan BackStep(int index, float phase, float stride, float weight)
    {
        float elapsed = Mathf.Repeat(phase - (index == 2 ? 0.5f : 0f), 1f);
        const float swing = 0.4f;
        float t = Mathf.Clamp01(elapsed / swing);
        float arc = Mathf.Sin(Mathf.PI * t);
        float along = elapsed < swing ? 0.5f - Mathf.SmoothStep(0f, 1f, t)
            : (elapsed - swing) / (1f - swing) - 0.5f;
        Vector3 point = contacts.walkSupport[index].position;
        point.z += along * stride;
        point.y += stride * 0.18f * arc * arc;
        return new StepPlan { valid = true, planted = elapsed >= swing, progress = t,
            reverseLocal = point, reverseWeight = weight };
    }

    private void OnDisable() => ResetContacts();

    internal void ResetContacts()
    {
        Phase = RunWeight = WalkWeight = PlannedYawRate = 0f;
        System.Array.Clear(plans, 0, plans.Length);
    }

    internal void Advance(Horse horse, bool allowed, float dt)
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
        if (horse.horizontalSpeed < 0f)
        {
            // Ground BlendTree reaches full WalkBackward at -0.2.
            float weight = Mathf.Clamp01(-animator.GetFloat(GroundSpeed) / 0.2f);
            PlannedYawRate = 0f;
            plans[0] = plans[1] = default;
            // Share one shortened stride so the two hind steps have equal travel.
            float stride = 0.65f * 0.5f * (Mathf.Abs(contacts.walkSupport[2].forwardDelta)
                + Mathf.Abs(contacts.walkSupport[3].forwardDelta));
            for (int i = 2; i < 4; i++)
                plans[i] = BackStep(i, Phase, stride, weight);
            return;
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
            Mathf.Lerp(contacts.walk.CycleSpeed, contacts.run.CycleSpeed, mix));
        for (int i = 0; i < plans.Length; i++)
            PlanStep(i, mix, period, strideVelocity);
    }
}
