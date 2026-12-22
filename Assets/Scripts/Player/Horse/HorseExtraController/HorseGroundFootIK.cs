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

    internal bool IsFrontFoot(HorseFootPoseReader reader) =>
        feet != null && feet.Length >= 2 && (reader == feet[0] || reader == feet[1]);

    [SerializeField] private Vector3[] ikTargetOffsets = new Vector3[4];
    [SerializeField, Tooltip("Fastest: one ray per foot. Simple: three-point ground plane. Best: one ray plus a predicted capsule cast.")]
    private GroundSampleQuality samplingQuality = GroundSampleQuality.Simple;
    [SerializeField] private LayerMask groundMask = 1 << 16;
    [SerializeField, Min(0.01f)] private float rayStartHeight = 0.5f;
    [SerializeField, Min(0.01f)] private float rayLength = 1.5f;
    [SerializeField, Min(0f)] private float groundProbeHalfLength = 0.08f;
    [SerializeField, Min(0.001f)] private float groundProbeRadius = 0.06f;
    [SerializeField, Min(0f)] private float groundProbePrediction = 0.05f;
    [SerializeField, Min(0f)] private float maxGroundSampleHeightDifference = 0.12f;
    [SerializeField, Range(0f, 90f)] private float maxGroundSampleNormalAngle = 20f;
    [SerializeField, Min(0.01f), Tooltip("胶囊检测与中心射线均有效时，超过此距离优先使用中心射线。")]
    private float maxGroundDistance = 0.65f;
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
    [SerializeField] private bool debugOnHint;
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
        public float backingLift, brakingClearance;
        public bool hasPreviousProbe;
        public Vector3 previousProbePosition;
        public int previousProbeSampleVersion;
        public float previousProbeSampleTime;
        public Vector3 groundCorrection;
        public Quaternion groundRotationOffset;
        public bool hasGroundRotationOffset;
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
    private HorseTurnFootController turnController;
    private HorseLocomotionFootController locomotion;
    internal HorseLocomotionFootController ActiveLocomotion =>
        locomotion && locomotion.isActiveAndEnabled ? locomotion : null;
    internal HorseTurnFootController ActiveTurn =>
        turnController && turnController.isActiveAndEnabled ? turnController : null;
    internal Vector3 BackingMotion => locomotion && locomotion.isActiveAndEnabled ? locomotion.BackingMotion : Vector3.zero;
    private struct StrideTrace
    {
        public bool initialized, inStance, recording;
        public int pose, startPose;
        public Vector3 motorPosition;
        public float time, hoofZ, distance, forward;
    }
    private readonly StrideTrace[] strideTraces = new StrideTrace[4];
    private readonly System.Collections.Generic.List<AnimatorClipInfo> strideClips =
        new System.Collections.Generic.List<AnimatorClipInfo>(4);
    private static readonly int StrideGroundState = Animator.StringToHash("Base Layer.Ground");
    private bool strideDebugActive;

    // Observe the last evaluated animator state, independently of steering or IK lock.
    private void TraceStrides()
    {
        var data = locomotion.ContactData;
        var anim = horse.anim;
        if (!data || data.walkSupport?.Length != 4 || data.runSupport?.Length != 4 ||
            !data.walk.clip || !data.run.clip || !horse.kcc || !anim || !anim.isInitialized ||
            anim.layerCount == 0 || anim.IsInTransition(0) || !horse.IsStableGrounded)
        {
            System.Array.Clear(strideTraces, 0, strideTraces.Length);
            return;
        }
        var state = anim.GetCurrentAnimatorStateInfo(0);
        anim.GetCurrentAnimatorClipInfo(0, strideClips);
        float walk = 0f, run = 0f;
        foreach (var clip in strideClips)
        {
            if (clip.clip == data.walk.clip) walk += clip.weight;
            if (clip.clip == data.run.clip) run += clip.weight;
        }
        if (state.fullPathHash != StrideGroundState || walk + run < 0.001f)
        {
            System.Array.Clear(strideTraces, 0, strideTraces.Length);
            return;
        }
        float mix = run / (walk + run);
        var motor = horse.kcc;
        Vector3 position = motor.TransientPosition;
        Vector3 forward = Vector3.ProjectOnPlane(motor.TransientRotation * Vector3.forward, Vector3.up).normalized;
        float speed = Vector3.ProjectOnPlane(motor.Velocity, Vector3.up).magnitude;
        for (int i = 0; i < strideTraces.Length && i < feet.Length; i++)
        {
            var foot = feet[i];
            ref StrideTrace trace = ref strideTraces[i];
            if (!foot || !foot.HasSampledPose) { trace = default; continue; }
            int pose = foot.SampledPoseVersion;
            if (trace.initialized && trace.pose == pose) continue;
            if (pose < trace.pose) trace = default;
            var w = data.walkSupport[i];
            var r = data.runSupport[i];
            float wSpan = w.stanceSeconds / data.walk.clip.length;
            float rSpan = r.stanceSeconds / data.run.clip.length;
            // Blend lift-off on the circle, as in SwingWindow.Timing.
            float end = w.strikePhase + wSpan;
            end += mix * Mathf.DeltaAngle(360f * end, 360f * (r.strikePhase + rSpan)) / 360f;
            float span = Mathf.Lerp(wSpan, rSpan, mix);
            bool stance = Mathf.Repeat(state.normalizedTime - end + span, 1f) < span;
            float hoofZ = Vector3.Dot(foot.SampledFootPosition - horse.transform.position, horse.transform.forward);
            if (trace.initialized && !trace.inStance && stance)
            {
                trace.recording = true;
                trace.startPose = pose;
                trace.time = foot.SampledPoseTime;
                trace.hoofZ = hoofZ;
                trace.distance = trace.forward = 0f;
            }
            else if (trace.recording)
            {
                Vector3 delta = Vector3.ProjectOnPlane(position - trace.motorPosition, Vector3.up);
                trace.distance += delta.magnitude;
                trace.forward += Vector3.Dot(delta, forward);
                if (!stance)
                {
                    float seconds = foot.SampledPoseTime - trace.time;
                    float dz = hoofZ - trace.hoofZ;
                    if (seconds > 0f)
                        Debug.Log($"[HorseStride] foot={foot.name}, poses={trace.startPose}-{pose}, walk={walk:F3}, run={run:F3}, " +
                            $"walkSec={w.stanceSeconds:F4}, walkDz={w.forwardDelta:F4}, walkNatural={w.NaturalSpeed:F3}, " +
                            $"runSec={r.stanceSeconds:F4}, runDz={r.forwardDelta:F4}, runNatural={r.NaturalSpeed:F3}, " +
                            $"stanceSec={seconds:F4}, animDz={dz:F4}, animNatural={-dz / seconds:F3}, " +
                            $"kccSpeed={speed:F3}, kccPath={trace.distance:F4}, kccMean={trace.distance / seconds:F3}, " +
                            $"kccForward={trace.forward:F4}, forwardMismatch={trace.forward + dz:F4}", this);
                    trace.recording = false;
                }
            }
            trace.initialized = true;
            trace.pose = pose;
            trace.inStance = stance;
            trace.motorPosition = position;
        }
    }

    private struct PlanTrace
    {
        public int version, lastVersion, bucket;
        public bool active, clipped;
        public Vector3 right;
        public float yaw, plannedYaw, phase, run;
        public HorseLocomotionFootController.StepPlan plan;
    }

    private readonly PlanTrace[] planTraces = new PlanTrace[4];

    private void CapturePlan(int index, HorseFootPoseReader reader)
    {
        if (index >= planTraces.Length || !reader.ProcessCallCount.IsCreated) return;
        ref PlanTrace trace = ref planTraces[index];
        trace.version = reader.ProcessCallCount[1];
        trace.right = horse.transform.right;
        trace.yaw = horse.TurnYawRate;
        trace.plannedYaw = locomotion.PlannedYawRate;
        trace.phase = locomotion.Phase;
        trace.run = locomotion.RunWeight;
        trace.plan = locomotion.ReadPlan(index);
    }

    // One row per rendered pose, after all four feet consumed their targets.
    private void TraceHoofWorldPositions()
    {
        if (feet.Length < 4 || !feet[0]) return;
        int pose = feet[0].SampledPoseVersion;
        for (int i = 0; i < 4; i++)
        {
            var foot = feet[i];
            ref PlanTrace trace = ref planTraces[i];
            if (!foot || !foot.FootTransform || !foot.HasSampledPose ||
                foot.SampledPoseVersion != pose || trace.version == trace.lastVersion ||
                foot.ProcessCallCount[2] != trace.version) return;
        }
        Debug.Log($"[HorseHoofWorld] frame={Time.frameCount}, pose={pose}, time={feet[0].SampledPoseTime:F4}, " +
                  $"LF={feet[0].FootTransform.position:F4}, RF={feet[1].FootTransform.position:F4}, " +
                  $"LR={feet[2].FootTransform.position:F4}, RR={feet[3].FootTransform.position:F4}", this);
    }

    // KCC interpolates the root after the fixed animation graph. Keep this correction
    // render-only: never feed an interpolated bend into the next animation sample.
    private struct RenderLeg
    {
        public Transform upper, middle, tip;
        public Quaternion upperLocal, middleLocal, tipLocal;
        public int contactVersion;
        public Vector3 renderedContact;

        public void Restore()
        {
            if (upper && middle && tip)
            {
                upper.localRotation = upperLocal;
                middle.localRotation = middleLocal;
                tip.localRotation = tipLocal;
            }
            upper = null;
        }

        public void Solve(HorseFootPoseReader reader, Vector3 target, Quaternion rotation)
        {
            Transform a = reader.Leg1Transform, b = reader.Leg2Transform, c = reader.Leg3Transform;
            Vector3 ab = b.position - a.position, bc = c.position - b.position;
            Vector3 axis = target - a.position;
            float distance = axis.magnitude;
            if (distance < 1e-5f) return;
            axis /= distance;
            // Preserve the bend plane of the actual Two Bone result, including its hint.
            Vector3 chain = c.position - a.position;
            Vector3 bend = Quaternion.FromToRotation(chain, axis) * Vector3.ProjectOnPlane(ab, chain);
            if (bend.sqrMagnitude < 1e-10f)
            {
                var ik = reader.IKConstraint;
                if (!ik || !ik.data.hint) return;
                bend = Vector3.ProjectOnPlane(ik.data.hint.position - a.position, axis);
                if (bend.sqrMagnitude < 1e-10f) return;
            }
            upper = a; middle = b; tip = c;
            upperLocal = a.localRotation; middleLocal = b.localRotation; tipLocal = c.localRotation;
            float along = Mathf.Clamp((ab.sqrMagnitude - bc.sqrMagnitude + distance * distance)
                / (2f * distance), -ab.magnitude, ab.magnitude);
            Vector3 desired = axis * along + bend.normalized * Mathf.Sqrt(Mathf.Max(0f, ab.sqrMagnitude - along * along));
            a.rotation = Quaternion.FromToRotation(ab, desired) * a.rotation;
            b.rotation = Quaternion.FromToRotation(c.position - b.position, target - b.position) * b.rotation;
            c.rotation = rotation;
        }
    }

    private readonly RenderLeg[] renderLegs = new RenderLeg[4];

    private void RestoreRenderLegs()
    {
        for (int i = 0; i < renderLegs.Length; i++)
            renderLegs[i].Restore();
    }

    internal Vector3 BackingTakeoff(int index, HorseFootPoseReader reader, Vector3 fallback)
    {
        ref RenderLeg leg = ref renderLegs[index];
        // Several physics ticks can run between renders. Never reuse an older step's contact.
        if (!reader.DebugSnapshots[0].plantedBack) return fallback;
        return leg.contactVersion == reader.SampledPoseVersion
            ? leg.renderedContact : reader.DebugSnapshots[0].plantedPoint;
    }

    private void RenderBackingContacts()
    {
        if (!horse || !locomotion || !locomotion.isActiveAndEnabled || feet == null ||
            !horse.IsStableGrounded || (!locomotion.HasDiagonalPlan && !(ActiveTurn && turnController.FinishingBacking))) return;
        for (int i = 0; i < feet.Length && i < renderLegs.Length; i++)
        {
            var reader = feet[i];
            if (!reader || !reader.isActiveAndEnabled || !reader.HasSampledPose ||
                !reader.DebugSnapshots.IsCreated || !reader.FootTransform || !reader.IKTarget) continue;
            var pose = reader.DebugSnapshots[0];
            if (pose.renderContactWeight <= 0f || !reader.Leg1Transform || !reader.Leg2Transform || !reader.Leg3Transform) continue;
            Transform tip = reader.Leg3Transform;
            Vector3 before = reader.FootTransform.position;
            Vector3 solvedTip = tip.position;
            Vector3 lever = Quaternion.Inverse(tip.rotation) * (before - tip.position);
            Vector3 desired = Vector3.Lerp(before, pose.plantedPoint, pose.renderContactWeight);
            Quaternion rotation = Quaternion.Slerp(tip.rotation, pose.plantedRotation, pose.renderContactWeight);
            if ((before - desired).sqrMagnitude > 1e-8f)
                renderLegs[i].Solve(reader, desired - rotation * lever, rotation);
            if (!pose.plantedBack) continue;
            renderLegs[i].renderedContact = reader.FootTransform.position;
            renderLegs[i].contactVersion = reader.SampledPoseVersion;
            if (!debugOnFootIKTarget) continue;
            Vector3 streamTarget = reader.AnimationJobIKTargetPosition;
            Vector3 sceneTarget = reader.IKTarget.position;
            Debug.Log($"[HorseBackingContact] frame={Time.frameCount}, pose={reader.SampledPoseVersion}, foot={reader.name}, " +
                    $"anchor={pose.plantedPoint:F4}, streamTarget={streamTarget:F4}, sceneTarget={sceneTarget:F4}, " +
                    $"solvedTip={solvedTip:F4}, solverError={Vector3.Distance(sceneTarget, solvedTip):F4}, " +
                    $"before={before:F4}, rendered={reader.FootTransform.position:F4}, " +
                    $"error={Vector3.Distance(reader.FootTransform.position, pose.plantedPoint):F4}, excess={pose.supportExcess:F4}", reader);
        }
    }

    private struct HintSample
    {
        public HorseBendTrace animated, core, input, solved, rendered;
        public int frame, version;
        public float weight;
    }

    private readonly HintSample[] hintHistory = new HintSample[2];
    private readonly HorseBendTrace[] solvedLegs = new HorseBendTrace[2];

    private static HorseBendTrace SceneLeg(HorseFootPoseReader reader)
    {
        var a = reader.Leg1Transform;
        var b = reader.Leg2Transform;
        var c = reader.Leg3Transform;
        var legRoot = reader.data.LegRoot;
        var result = new HorseBendTrace
        {
            root = legRoot ? legRoot.localRotation : Quaternion.identity,
            upper = a.localRotation, middle = b.localRotation, tip = c.localRotation
        };
        result.Measure(a.position, b.position, c.position, reader.IKConstraint.data.hint.position);
        return result;
    }

    private static Vector4 RotationDelta(HorseBendTrace a, HorseBendTrace b) => new Vector4(
        Quaternion.Angle(a.root, b.root), Quaternion.Angle(a.upper, b.upper),
        Quaternion.Angle(a.middle, b.middle), Quaternion.Angle(a.tip, b.tip));

    private static bool Changed(HorseBendTrace a, HorseBendTrace b)
    {
        Vector4 d = RotationDelta(a, b);
        return Vector3.Angle(a.bend, b.bend) >= 20f || a.signedDistance * b.signedDistance < 0f ||
               Mathf.Max(Mathf.Max(d.x, d.y), Mathf.Max(d.z, d.w)) >= 15f;
    }

    private static string Describe(string stage, HorseBendTrace a, HorseBendTrace b) =>
        $" {stage}[bendJump={Vector3.Angle(a.bend, b.bend):F1}° signedMm={a.signedDistance * 1000f:F1}->{b.signedDistance * 1000f:F1} localDeg={RotationDelta(a, b):F1}]";

    private void TraceHints(bool rendered)
    {
        for (int i = 0; i < 2 && i < feet.Length; i++)
        {
            var reader = feet[i];
            ref HintSample sample = ref hintHistory[i];
            if (!reader || !reader.isActiveAndEnabled || !reader.HasSampledPose ||
                !reader.DebugSnapshots.IsCreated || !reader.DebugSnapshots[0].hasHintTrace ||
                !reader.Leg1Transform || !reader.Leg2Transform || !reader.Leg3Transform ||
                !reader.IKConstraint || !reader.IKConstraint.data.hint)
            {
                sample = default;
                continue;
            }
            if (!rendered)
            {
                solvedLegs[i] = SceneLeg(reader);
                continue;
            }

            var pose = reader.DebugSnapshots[0];
            HintSample prev = sample;
            sample = new HintSample
            {
                frame = Time.frameCount, version = reader.SampledPoseVersion, weight = pose.hintWeight,
                animated = pose.animated, core = pose.compensated, input = pose.beforeIK,
                solved = solvedLegs[i], rendered = SceneLeg(reader)
            };
            bool first = prev.version == 0 || prev.frame != sample.frame - 1 || prev.version > sample.version;
            if (first) prev = sample;
            if (first || Changed(prev.animated, sample.animated) || Changed(prev.core, sample.core) ||
                Changed(prev.input, sample.input) || Changed(prev.solved, sample.solved) ||
                Changed(prev.rendered, sample.rendered) || Mathf.Abs(prev.weight - sample.weight) >= 0.25f)
                Debug.Log($"[HorseHint] {reader.name} frame={sample.frame} pose={prev.version}->{sample.version} first={first} " +
                    $"weight={prev.weight:F3}->{sample.weight:F3} ikWeight={reader.IKConstraint.weight:F2} " +
                    $"inputJump={Vector3.Angle(prev.input.bend, sample.input.bend):F1}° solvedJump={Vector3.Angle(prev.solved.bend, sample.solved.bend):F1}° " +
                    $"correction={Vector3.Angle(sample.input.bend, sample.solved.bend):F1}° targetRatio={pose.hintTargetRatio:F4}" +
                    Describe("Anim", prev.animated, sample.animated) + Describe("Core", prev.core, sample.core) +
                    Describe("Reader", prev.input, sample.input) + Describe("IK", prev.solved, sample.solved) +
                    Describe("Render", prev.rendered, sample.rendered) +
                    $" IKDeltaDeg={RotationDelta(sample.input, sample.solved):F1}", reader);
        }
    }

    private void LateUpdate()
    {
        RestoreRenderLegs();
        if (debugOnHint && feet != null) TraceHints(false);
        RenderBackingContacts();
        if (debugOnHint && feet != null) TraceHints(true);
        if (!debugOnFootIKTarget || !horse || !locomotion || !locomotion.isActiveAndEnabled || feet == null) return;
        TraceHoofWorldPositions();
        for (int i = 0; i < feet.Length && i < planTraces.Length; i++)
        {
            var reader = feet[i];
            ref PlanTrace trace = ref planTraces[i];
            if (!reader || !reader.FootTransform || !reader.HasSampledPose ||
                trace.version == trace.lastVersion || reader.ProcessCallCount[2] != trace.version) continue;
            trace.lastVersion = trace.version;
            var plan = trace.plan;
            var pose = reader.DebugSnapshots[0];
            bool active = plan.valid;
            if (!active && !trace.active) continue;
            // Sample each tenth of swing, stance changes and clipping transitions.
            int bucket = Mathf.FloorToInt(plan.progress * 10f);
            if (plan.planted) bucket += 12;
            bool clipped = pose.turnReachCut > 0.0001f;
            bool changed = active != trace.active || bucket != trace.bucket || clipped != trace.clipped;
            trace.active = active;
            trace.bucket = bucket;
            trace.clipped = clipped;
            // Reversals can move a rear target without crossing a progress bucket.
            bool rearBacking = plan.backing && i >= 2;
            if (!changed && !rearBacking) continue;

            float before = Vector3.Dot(pose.stepBeforeReach, trace.right);
            float after = Vector3.Dot(pose.stepAfterReach, trace.right);
            float actual = Vector3.Dot(reader.FootTransform.position - reader.SampledFootPosition, horse.transform.right);
            string stage = !active ? "Exit" : plan.planted ? "Stance" : "Swing";
            string rear = rearBacking ? $", planned={plan.point:F4}, rendered={reader.FootTransform.position:F4}, lift={plan.lift:F4}" : "";
            Debug.Log($"[HorseStepPlan] foot={reader.name}, pose={reader.SampledPoseVersion}, command={trace.version}, " +
                $"stage={stage}, phase={trace.phase:F4}, run={trace.run:F3}, progress={plan.progress:F3}, " +
                $"yawDegSec={trace.yaw:F2}, plannedYawDegSec={trace.plannedYaw:F2}, turnOffset={plan.turnOffset:F3}, beforeReach={before:F4}, " +
                $"afterReach={after:F4}, actualLateral={actual:F4}, reachCut={pose.turnReachCut:F4}{rear}", reader);
        }
    }

    private float[] latestBodyFootOffsets;
    private bool[] latestBodyFootOffsetValid;
    private Vector3[] latestGroundSamplePoints;
    private bool[] latestGroundSampleValid;
    private float nextDiagnosticTime;
    private float[] nextTargetDiagnosticTimes;

    private void Awake()
    {
        horse = GetComponentInParent<Horse>();
        if (horse)
        {
            turnController = horse.GetComponent<HorseTurnFootController>();
            locomotion = horse.GetComponent<HorseLocomotionFootController>();
        }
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

    private void OnDisable()
    {
        RestoreRenderLegs();
        if (locomotion) locomotion.ResetContacts();
    }

    private void OnDestroy()
    {
        if (forefeetGroundingRoot)
            Destroy(forefeetGroundingRoot.gameObject);
    }

    // The horse Animator uses AnimatePhysics; write each target before that fixed-step rig evaluation.
    private void FixedUpdate()
    {
        RestoreRenderLegs();
        if (feet == null)
            return;

        EnsureFootStates();
        bool allowGroundIK = !SuppressGroundIK();
        UpdateForefeetGroundingRoot();
        bool traceEnabled = debugOnFootIKTarget && horse && locomotion && locomotion.isActiveAndEnabled;
        if (traceEnabled != strideDebugActive)
        {
            strideDebugActive = traceEnabled;
            System.Array.Clear(strideTraces, 0, strideTraces.Length);
        }
        if (traceEnabled) TraceStrides();
        bool advancedTurn = false;

        for (int i = 0; i < feet.Length; i++)
        {
            HorseFootPoseReader foot = feet[i];
            if (!foot || !foot.Leg1Transform || !foot.Leg2Transform ||
                !foot.Leg3Transform || !foot.FootTransform || !foot.IKTarget)
            {
                if (debugOnFootIK) LogDiagnostic($"foot[{i}] reader or bone reference is missing");
                continue;
            }

            int poseVersion = foot.SampledPoseVersion;
            if (poseVersion >= 0 && poseVersion == footStates[i].previousProbeSampleVersion)
                continue;

            if (!advancedTurn)
            {
                if (turnController && turnController.isActiveAndEnabled)
                    turnController.AdvanceTurn(this, feet, allowGroundIK, Time.fixedDeltaTime);
                if (locomotion && locomotion.isActiveAndEnabled)
                    locomotion.Advance(this, horse, feet, allowGroundIK, Time.fixedDeltaTime);
                advancedTurn = true;
            }
            UpdateFoot(i, foot, ref footStates[i], allowGroundIK, Time.fixedDeltaTime);
        }
    }

    internal float BackingRootLimit => turnController ? turnController.RootAngleLimit : 0f;

    internal Vector3 FrontReachVector(int index, Vector3 up, float yaw, out float reach)
    {
        // AdvanceTurn requires a sampled pose. Use a single stream evaluation for
        // both the physical segment lengths and the uncompensated target vector.
        HorseFootPoseDebugSnapshot pose = feet[index].DebugSnapshots[0];
        reach = Mathf.Max(0f, pose.preTwoBoneMaxReach - HorseFootTarget.ReachMargin);

        ref FootRuntimeState state = ref footStates[index];
        Vector3 offset = state.groundCorrection;
        if (ikTargetOffsets != null && index < ikTargetOffsets.Length)
            offset += transform.TransformVector(ikTargetOffsets[index]);
        Vector3 baseReach = pose.animatedReach + Vector3.Project(offset, up);
        Vector3 lever = pose.hoofLever;
        Quaternion tilt = state.hasGroundRotationOffset
            ? Quaternion.Slerp(Quaternion.identity, state.groundRotationOffset, footRotationWeight)
            : Quaternion.identity;
        return baseReach + lever - tilt * (Quaternion.AngleAxis(yaw, up) * lever);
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

    private bool TryGetLegPairGround(int first, Vector3 up, out RaycastHit hit)
    {
        hit = default;
        HorseFootPoseReader left = feet[first];
        HorseFootPoseReader right = feet[first + 1];
        if (!left || !right || !left.HasSampledPose || !right.HasSampledPose)
            return false;

        Vector3 center = (left.SampledFootPosition + right.SampledFootPosition) * 0.5f;
        // Look below a crest without extending the individual hoof casts.
        float bodyRayLength = rayStartHeight + 10f * maxGroundCorrectionDistance;
        return Physics.Raycast(center + up * rayStartHeight, -up, out hit,
                bodyRayLength, groundMask, QueryTriggerInteraction.Ignore) && IsValidGroundHit(hit, up);
    }

    public bool TryGetBodyGroundFrame(out Vector3 supportPoint, out Vector3 slopeForward)
    {
        supportPoint = slopeForward = Vector3.zero;
        Vector3 up = GetCharacterUp();
        if (feet == null || feet.Length < 4 ||
            !TryGetLegPairGround(0, up, out RaycastHit front) ||
            !TryGetLegPairGround(2, up, out RaycastHit rear))
            return false;

        Vector3 forward = Vector3.ProjectOnPlane(GetCharacterForward(), up).normalized;
        Vector3 frontToRear = front.point - rear.point;
        float run = Vector3.Dot(frontToRear, forward);
        if (run < 0.1f)
            return false;

        float rise = Vector3.Dot(frontToRear, up);
        // A deep probe can see the grass below a ramp edge. Only use the height
        // difference if either surface can account for it within leg travel.
        Vector3 span = frontToRear - up * rise;
        float frontRise = -Vector3.Dot(front.normal, span) / Mathf.Max(.01f, Vector3.Dot(front.normal, up));
        float rearRise = -Vector3.Dot(rear.normal, span) / Mathf.Max(.01f, Vector3.Dot(rear.normal, up));
        if (rise < Mathf.Min(frontRise, rearRise) - maxGroundCorrectionDistance ||
            rise > Mathf.Max(frontRise, rearRise) + maxGroundCorrectionDistance)
        {
            var upper = rise > 0f ? front : rear;
            slopeForward = (forward - up * (Vector3.Dot(upper.normal, forward) /
                Mathf.Max(.01f, Vector3.Dot(upper.normal, up)))).normalized;
            supportPoint = upper.point;
            return true;
        }
        slopeForward = (forward + up * (rise / run)).normalized;
        supportPoint = (front.point + rear.point) * 0.5f;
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
        // Share residual support extension with the existing filtered pelvis, never sum the legs.
        float supportDrop = 0f;
        if (horse && locomotion && locomotion.isActiveAndEnabled && locomotion.HasDiagonalPlan)
        {
            for (int i = 0; i < feet.Length && i < 4; i++)
                if (feet[i] && feet[i].HasSampledPose && locomotion.ReadPlan(i).planted)
                    supportDrop = Mathf.Max(supportDrop, feet[i].DebugSnapshots[0].supportExcess);
        }
        float unclampedTarget = -lowerOffset + liftOffset - Mathf.Min(0.05f, supportDrop);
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

    private bool SuppressGroundIK()
    {
        if (!horse || horse.stateMachine == null || horse.stateMachine.currentState == null)
            return false;

        return horse.stateMachine.currentState == horse.deathState ||
               horse.stateMachine.currentState == horse.jumpState ||
               horse.stateMachine.currentState == horse.airState;
    }

    // Plan against the last sampled pose before probing. The job checks the live pose again.
    internal static Vector3 LimitTravelTurn(Vector3 step, Vector3 leg, Vector3 arm, float length, float limit)
    {
        float distance = step.magnitude;
        if (length <= HorseFootTarget.ReachMargin || distance < 0.0001f) return step;
        float reach = length - HorseFootTarget.ReachMargin;
        if ((leg + step * 2f).sqrMagnitude <= reach * reach) return step;

        Quaternion delta = HorseFootTarget.RootCorrection(arm, leg + step, reach,
            limit * Mathf.Clamp01(distance / 0.1f));
        leg -= delta * arm - arm;
        Vector3 direction = step / distance;
        float capacity = HorseFootTarget.StepCapacity(leg, direction, reach);
        // Join the free step to the reach cap with matching slopes at both ends.
        if (distance <= capacity * 0.5f) return step;
        if (distance >= capacity * 1.5f) return direction * capacity;
        float excess = distance - capacity * 0.5f;
        return direction * (distance - excess * excess / (2f * capacity));
    }

    private void UpdateFoot(int index, HorseFootPoseReader foot, ref FootRuntimeState state,
        bool allowGroundIK, float deltaTime)
    {
        Vector3 probePosition = foot.HasSampledPose
            ? foot.SampledFootPosition
            : foot.FootTransform.position;
        Transform groundingRoot = GetGroundingRoot(index, foot);
        Vector3 up = groundingRoot ? groundingRoot.up : GetCharacterUp();
        Vector3 animatedHoof = probePosition;
        HorseTurnFootController.TurnFoot turn = default;
        Vector3 lockUp = GetCharacterUp();
        Vector3 step = Vector3.zero;
        float lockWeight = turnController && turnController.isActiveAndEnabled
            ? turnController.GetStep(index, animatedHoof, lockUp, out turn, out step)
            : 0f;
        bool backing = false;
        bool handoff = turnController && turnController.isActiveAndEnabled && allowGroundIK &&
            horse && horse.IsStableGrounded && foot.HasSampledPose && index < 4;
        float anchorWeight = handoff ? (turnController.TargetStationary ? 1f : 0f) : lockWeight;
        Vector3 targetOffset = ikTargetOffsets != null && index < ikTargetOffsets.Length
            ? transform.TransformVector(ikTargetOffsets[index])
            : Vector3.zero;
        Vector3 travelStep = Vector3.zero;
        HorseFootTarget command = new HorseFootTarget { up = lockUp };
        if (locomotion && locomotion.isActiveAndEnabled && foot.HasSampledPose && (handoff || lockWeight < 1f))
        {
            var plan = locomotion.ReadPlan(index);
            if (plan.backing)
            {
                backing = true;
                command.plantedBack = plan.planted;
                float edge = Mathf.Min(plan.progress, 1f - plan.progress);
                command.renderContactWeight = plan.planted ? 1f :
                    1f - Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(edge / 0.25f));
                lockWeight = anchorWeight = 1f;
                turn.point = plan.point;
                turn.heading = plan.heading;
                turn.localForward = plan.localForward;
                turn.swinging = !plan.planted;
                state.backingLift = plan.lift;
                float swing = plan.planted ? 0f : Mathf.Sin(Mathf.PI * plan.progress);
                float angle = index < 2 ? 6f : 9f + 3f * swing;
                command.backingPitch = angle * HorseLocomotionFootController.BackingWeight(horse.horizontalSpeed / horse.RigScale);
                step = Vector3.ProjectOnPlane(plan.point - animatedHoof, lockUp);
            }
            else if (plan.valid)
            {
                float travel = (handoff ? 1f : 1f - lockWeight) *
                    HorseLocomotionFootController.TravelBlend(Mathf.Abs(horse.horizontalSpeed) / horse.RigScale);
                command.turnOffset = Vector3.ProjectOnPlane(plan.turnOffset, lockUp) * travel;
                if (handoff && command.turnOffset.sqrMagnitude > 1e-8f)
                {
                    var pose = foot.DebugSnapshots[0];
                    Quaternion previousTilt = state.hasGroundRotationOffset
                        ? Quaternion.Slerp(Quaternion.identity, state.groundRotationOffset, footRotationWeight)
                        : Quaternion.identity;
                    Vector3 leg = pose.animatedReach + targetOffset + state.groundCorrection
                                + pose.hoofLever - previousTilt * pose.hoofLever;
                    command.turnOffset = LimitTravelTurn(command.turnOffset, leg, pose.rootArm,
                        pose.preTwoBoneMaxReach, turnController.RootAngleLimit);
                }
                travelStep = command.turnOffset;
            }
        }
        if (!backing && turnController && turnController.TargetStationary)
            state.backingLift = 0f;
        else if (!backing)
            state.backingLift = allowGroundIK ? Mathf.MoveTowards(state.backingLift, 0f, deltaTime) : 0f;
        float lift = Mathf.Max(turn.lift, state.backingLift);
        Vector3 travelHoof = animatedHoof + travelStep;
        float startSupport = 0f, startClearance = 0f, brakingLift = 0f;
        if (handoff && !backing && anchorWeight <= 0f && ActiveLocomotion)
        {
            if (turnController.BrakingTurn && locomotion.ReadPlan(index).valid)
                brakingLift = locomotion.BrakingLift(index, out startSupport);
            else
            {
                startClearance = locomotion.StartLift(index, out startSupport);
                // Walk can already be mid-swing while its first lift is still near zero.
                // Keep the outgoing contact until the launch arc clears the ground.
                if (lockWeight > 0f && horse.horizontalSpeed > .1f)
                {
                    float clearance = Mathf.SmoothStep(0f, 1f, startClearance / (.08f * horse.RigScale));
                    startSupport = Mathf.Max(startSupport, lockWeight * (1f - clearance));
                }
            }
            // Catch the outgoing hoof progressively as its swing descends.
            startSupport *= 1f - Mathf.SmoothStep(0f, 1f, lift / (.08f * horse.RigScale));
        }
        // Finish the outgoing Walk arc even if the pivot starts on the other diagonal.
        state.brakingClearance = handoff ? Mathf.MoveTowards(state.brakingClearance, brakingLift, deltaTime) : 0f;
        startClearance = Mathf.Max(startClearance, state.brakingClearance);
        // Keep the planar anchor, but only freeze the 3D contact once the hoof has landed.
        if (state.brakingClearance > 0f) command.plantedBack = false;
        if (handoff)
        {
            // Locate the probe without advancing the transition before the terrain hit is known.
            Vector3 priorShift = Vector3.ProjectOnPlane(targetOffset + state.groundCorrection + up * lift, lockUp);
            Vector3 residual = turnController.Handoff(index, travelHoof + priorShift,
                turn.point, lockUp, deltaTime, anchorWeight > 0f, startSupport, preview: true);
            if (anchorWeight > 0f)
            {
                command.turnOffset = Vector3.zero;
                travelStep = Vector3.ProjectOnPlane(turn.point - animatedHoof, lockUp);
            }
            step = travelStep + residual;
        }
        else step += travelStep;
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

        Vector3 origin = probePosition + up * rayStartHeight;
        bool hasGroundSample = TryGetGroundSample(probePosition, origin, probePrediction, up,
            groundingRoot ? groundingRoot.forward : GetCharacterForward(),
            groundingRoot ? groundingRoot.right : (horse ? horse.transform.right : transform.right),
            out GroundSample sample);
        state.previousProbePosition = probePosition;
        state.previousProbeSampleVersion = poseVersion;
        state.previousProbeSampleTime = poseVersion < 0 ? Time.time : foot.SampledPoseTime;
        state.hasPreviousProbe = true;

        bool rootGrounded = horse && horse.kcc &&
                            (horse.kcc.GroundingStatus.FoundAnyGround || horse.HasGroundingGrace ||
                             horse.IsBlockedBySteepSlope);
        // The cast range and hit validation determine support. Limit travel separately.
        bool applyGroundCorrection = allowGroundIK && rootGrounded;
        bool useFallback = !hasGroundSample && applyGroundCorrection;
        latestGroundSampleValid[index] = hasGroundSample && applyGroundCorrection;
        latestBodyFootOffsetValid[index] = false;
        if (hasGroundSample)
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
        if (hasGroundSample)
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
        else if (useFallback && rootYOffset < rayLength - rayStartHeight - footHeight)
        {
            // A high swing can put flat ground beyond cast range. Let correction
            // decay to zero there, retaining the virtual plane for lower misses.
            heightFromGround = Vector3.Dot(probePosition - groundingRoot.position, up)
                               - footHeight - rootYOffset;
        }
        Quaternion groundTilt = Quaternion.identity;
        float groundPitch = 0f;
        float groundRoll = 0f;
        float offsetTarget = applyGroundCorrection
            ? Mathf.Clamp(heightFromGround, -maxGroundCorrectionDistance, maxGroundCorrectionDistance)
            : 0f;
        correction = -up * offsetTarget;
        if (applyGroundCorrection && hasGroundSample)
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
        latestBodyFootOffsetValid[index] = latestGroundSampleValid[index];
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
        Vector3 lockedTranslation = Vector3.ProjectOnPlane(translation, lockUp);
        if (handoff)
        {
            // The job cancels this shift at the anchor and applies it once during travel.
            Vector3 residual = turnController.Handoff(index, travelHoof + lockedTranslation,
                turn.point, lockUp, deltaTime, anchorWeight > 0f, startSupport);
            command.turnOffset += residual;
            step = travelStep + residual;
        }
        command.translation = translation;
        if (applyGroundCorrection && hasGroundSample)
        {
            // The launch arc is a minimum clearance, not an additive lift over Walk.
            bool completingStep = turnController && turnController.BridgingBacking;
            float clearance = backing || completingStep ? Mathf.Max(lift, startClearance) : startClearance;
            command.groundPoint = sample.point + up * clearance;
            command.groundNormal = sample.normal;
            // Keep the combined terrain correction within the existing distance budget.
            Vector3 planar = Vector3.ProjectOnPlane(state.groundCorrection, lockUp) * (1f - anchorWeight);
            float remainingSq = maxGroundCorrectionDistance * maxGroundCorrectionDistance - planar.sqrMagnitude;
            command.maxPenetrationLift = Mathf.Max(0f, Mathf.Sqrt(Mathf.Max(0f, remainingSq))
                - Vector3.Dot(state.groundCorrection, lockUp));
        }
        command.anchor = turn.point;
        command.lockWeight = lockWeight;
        command.anchorWeight = anchorWeight;
        command.rootAngleLimit = turnController && (lockWeight > 0f || command.turnOffset.sqrMagnitude > 0f) && allowGroundIK &&
            rootGrounded && weight > 0f ? turnController.RootAngleLimit : 0f;
        command.turnProgress = turn.duration > 0f ? Mathf.Clamp01(turn.elapsed / turn.duration) : 0f;
        if (!backing && ActiveTurn && turnController.FinishingBacking)
        {
            command.plantedBack = !turn.swinging;
            float edge = Mathf.Min(command.turnProgress, 1f - command.turnProgress);
            command.renderContactWeight = turn.swinging ? 1f - Mathf.SmoothStep(0f, 1f, edge / 0.25f) : 1f;
        }
        command.turnLift = lift;
        command.heading = turn.heading;
        command.localForward = turn.localForward;
        float effectiveWeight = applyGroundCorrection ? weight : 0f;
        TwoBoneIKConstraint ikConstraint = foot.IKConstraint;
        if (effectiveWeight <= 0f || !hasGroundSample)
        {
            command.plantedBack = false;
            command.renderContactWeight = 0f;
        }
        command.tracePose = debugOnPoseReader;
        command.traceHint = debugOnHint && IsFrontFoot(foot);
        command.traceTarget = debugOnFootIKTarget;
        if (ikConstraint && Mathf.Abs(ikConstraint.weight - effectiveWeight) > 0.0001f)
            ikConstraint.weight = effectiveWeight;
        foot.SetGroundIKTarget(command);
        foot.SetGroundIKTargetRotation(tilt);
        if (debugOnFootIKTarget && horse && locomotion && locomotion.isActiveAndEnabled)
            CapturePlan(index, foot);

        if (!debugOnFootIKTarget && (!debugOnFootIK || Time.unscaledTime < nextDiagnosticTime))
            return;

        Vector3 fallback = foot.HasSampledPose
            ? foot.SampledLeg3Position
            : foot.Leg3Transform.position;
        Quaternion estimatedRotation = command.ApplyHeading(foot.SampledLeg3Rotation, tilt);
        Vector3 estimatedOffset = translation + step - lockedTranslation * anchorWeight;
        // Estimate for diagnostics only. The job uses the current animated hoof offset.
        Vector3 finalTargetPosition = animatedHoof + estimatedOffset - estimatedRotation * (animatedHoof - fallback);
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
                      $"rayOrigin={(origin + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"rayEnd={(probePosition + up * (rayStartHeight - rayLength) + (samplingQuality == GroundSampleQuality.Fastest ? probePrediction : Vector3.zero)):F3}, " +
                      $"center={FormatHit(sample.hitCenter, sample.centerHit, sample.validCenter)}, " +
                      $"front={FormatHit(sample.hitFront, sample.frontHit, sample.validFront)}, " +
                      $"side={FormatHit(sample.hitSide, sample.sideHit, sample.validSide)}, " +
                      $"capsule={FormatHit(sample.capsuleHit, sample.capsuleHitInfo, sample.capsuleValid)}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"sampleUsable={hasGroundSample}, rootGrounded={rootGrounded}, fallback={useFallback}, " +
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
                      $"turnOffset={command.turnOffset:F4}, " +
                      $"gaitPhase={(locomotion ? locomotion.Phase : 0f):F3}, walkWeight={(locomotion ? locomotion.WalkWeight : 0f):F3}, runWeight={(locomotion ? locomotion.RunWeight : 0f):F3}, " +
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

        if (debugOnFootIK) LogDiagnostic($"foot[{index}] reader={foot.name}, " +
                      $"samples={(hasGroundSample ? sample.sampleCount : 0)}, " +
                      $"rayHit={hasGroundSample}, " +
                      $"distance={(hasGroundSample ? sample.distance : float.PositiveInfinity):F3}, " +
                      $"target={finalTargetPosition:F3}, weight={effectiveWeight:F2}, " +
                      $"mask={groundMask.value}");
    }

    private bool TryGetGroundSample(Vector3 probePosition, Vector3 origin,
        Vector3 prediction, Vector3 up,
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

        if (!horse) return true;
        if (hit.collider.transform.IsChildOf(horse.transform)) return false;
        var motor = horse.kcc;
        if (!motor || !motor.GroundingStatus.IsStableOnGround) return true;

        // A horizontal box top can pass the slope test even when its side blocks the motor.
        Vector3 ground = motor.GroundingStatus.GroundPoint;
        float rise = Vector3.Dot(hit.point - ground, up);
        if (rise <= .025f) return true;
        if (horse.IsBlockedStep(hit.collider)) return false;
        float step = motor.StepHandling == KinematicCharacterController.StepHandlingMethod.None
            ? 0f : motor.MaxStepHeight;
        if (rise <= step + .01f) return true;

        Vector3 across = Vector3.ProjectOnPlane(hit.point - ground, up);
        if (across.sqrMagnitude < .0001f) return true;
        // Test the face of the sampled surface, leaving continuous ramps and stairs usable.
        var ray = new Ray(ground + up * (step + .005f), across.normalized);
        return !hit.collider.Raycast(ray, out var face, across.magnitude + .01f) ||
               Vector3.Angle(face.normal, up) <= motor.MaxStableSlopeAngle;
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
