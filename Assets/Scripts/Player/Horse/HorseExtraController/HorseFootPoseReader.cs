using Unity.Collections;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Animations.Rigging;

[System.Serializable]
public struct HorseFootPoseReaderData : IAnimationJobData
{
    [SerializeField] private Transform leg1;
    [SerializeField] private Transform leg2;
    [SerializeField] private Transform leg3;
    [SerializeField] private Transform legRoot;
    [SerializeField] private Transform foot;
    [SerializeField] private Transform ikTarget;

    public Transform Leg1 => leg1;
    public Transform Leg2 => leg2;
    public Transform Leg3 => leg3;
    public Transform LegRoot => legRoot;
    public Transform Foot => foot;
    public Transform IKTarget => ikTarget;

    bool IAnimationJobData.IsValid() => leg1 && leg2 && leg3 && legRoot && foot && ikTarget;

    void IAnimationJobData.SetDefaultValues()
    {
        leg1 = leg2 = leg3 = legRoot = foot = ikTarget = null;
    }
}

public struct HorseBendTrace
{
    public Vector3 bend;
    public float signedDistance;
    public Quaternion root, upper, middle, tip;

    public void Measure(Vector3 a, Vector3 b, Vector3 c, Vector3 hint)
    {
        bend = Vector3.ProjectOnPlane(b - a, c - a);
        signedDistance = Vector3.Dot(bend, Vector3.ProjectOnPlane(hint - a, c - a).normalized);
    }
}

public struct HorseFootPoseDebugSnapshot
{
    public HorseBendTrace animated, compensated, beforeIK;
    public bool hasHintTrace;
    public float hintWeight, hintTargetRatio;
    public Vector3 beforePosition;
    public Quaternion beforeRotation;
    public Vector3 afterPosition;
    public Quaternion afterRotation;
    public int handleValid;
    public Vector3 postCoreLeg1Position;
    public float postCoreRequestedTargetDistance;
    public Vector3 preTwoBoneLeg1Position;
    public Vector3 preTwoBoneTargetPosition;
    public float preTwoBoneTargetDistance;
    public float preTwoBoneUpperLength;
    public float preTwoBoneLowerLength;
    public float preTwoBoneMaxReach;
    public float preTwoBoneReachExcess;
    public float turnReachCut;
    public bool plantedBack;
    public float renderContactWeight;
    public Vector3 plantedPoint;
    public Quaternion plantedRotation;
    public float supportExcess;
    public Vector3 stepBeforeReach, stepAfterReach;
    public Vector3 animatedReach, hoofLever, rootArm;
    public float turnProgress, turnLift;
}

public struct HorseFootTarget
{
    internal const float ReachMargin = 0.005f;
    public Vector3 translation;
    public Vector3 groundPoint, groundNormal;
    public float maxPenetrationLift;
    public bool tracePose, traceTarget, traceHint;

    // Distance along the proposed step to the far side of the leg's reach sphere.
    internal static float StepCapacity(Vector3 leg, Vector3 direction, float reach)
    {
        float along = Vector3.Dot(leg, direction);
        float remaining = reach * reach - leg.sqrMagnitude + along * along;
        return Mathf.Max(0f, Mathf.Sqrt(Mathf.Max(0f, remaining)) - along);
    }

    public Vector3 anchor;
    public Vector3 up;
    public float lockWeight, anchorWeight, rootAngleLimit;
    public float backingPitch, renderContactWeight;
    public bool plantedBack;
    public Vector3 turnOffset;

    // arm: Bone_* to Leg1. target: Leg1 to the requested Leg3. Rotate the
    // arm just far enough to put Leg1 inside the sphere around the target.
    internal static Quaternion RootCorrection(Vector3 arm, Vector3 target, float reach, float limit)
    {
        if (limit <= 0f || reach <= 0f || target.sqrMagnitude <= reach * reach)
            return Quaternion.identity;
        Vector3 radial = arm + target;
        Vector3 axis = Vector3.Cross(arm, radial);
        float product = arm.magnitude * radial.magnitude;
        if (product < 1e-7f || axis.sqrMagnitude < 1e-12f) return Quaternion.identity;
        float cosine = (arm.sqrMagnitude + radial.sqrMagnitude - reach * reach) / (2f * product);
        float allowed = Mathf.Acos(Mathf.Clamp(cosine, -1f, 1f));
        float current = Mathf.Atan2(axis.magnitude, Vector3.Dot(arm, radial));
        float angle = Mathf.Clamp((current - allowed) * Mathf.Rad2Deg, 0f, limit);
        Quaternion delta = Quaternion.AngleAxis(angle, axis.normalized);
        return (radial - delta * arm).sqrMagnitude < target.sqrMagnitude ? delta : Quaternion.identity;
    }
    public float turnProgress, turnLift;
    public Vector3 localForward, heading;

    internal Quaternion ApplyHeading(Quaternion animated, Quaternion tilt)
    {
        if (lockWeight <= 0f) return tilt;
        Vector3 from = Vector3.ProjectOnPlane(animated * localForward, up);
        Vector3 to = Vector3.ProjectOnPlane(heading, up);
        if (from.sqrMagnitude < 1e-6f || to.sqrMagnitude < 1e-6f) return tilt;
        float yaw = Vector3.SignedAngle(from, to, up);
        const float limit = HorseTurnFootController.MaxSupportYaw;
        return tilt * Quaternion.AngleAxis(Mathf.Clamp(yaw, -limit, limit) * lockWeight, up);
    }
}

public struct HorseFootPoseReaderJob : IWeightedAnimationJob
{
    public TransformStreamHandle leg1;
    public TransformStreamHandle leg2;
    public TransformStreamHandle leg3;
    public TransformStreamHandle legRoot;
    public TransformStreamHandle foot;
    public TransformStreamHandle ikTarget;
    public TransformStreamHandle animatorRoot;
    public FloatProperty frontHintWeight;
    public TransformStreamHandle diagnosticHint;
    [ReadOnly] public NativeArray<Pose> undoPelvis;
    public int undoIndex;
    public bool ownsIdentityPose;
    public NativeArray<Vector3> positions;
    public NativeArray<HorseFootTarget> groundTargets;
    public NativeArray<Quaternion> legRootRotationOffsets;
    public NativeArray<Quaternion> rotations;
    public NativeArray<HorseFootPoseDebugSnapshot> debugSnapshots;
    public NativeArray<int> processCallCount;
    public NativeArray<float> poseElapsedTime;
    public FloatProperty jobWeight { get; set; }

    public void ProcessRootMotion(AnimationStream stream) { }

    public void ProcessAnimation(AnimationStream stream)
    {
        processCallCount[0]++;
        processCallCount[2] = processCallCount[1];
        poseElapsedTime[0] += stream.deltaTime;

        // HorsePelvisConstraint runs earlier in this Rig. Capture its effect before this
        // reader applies the per-leg root rotation and writes the Two Bone target.
        Vector3 postCoreLeg1Position = leg1.GetPosition(stream);
        // Keep the compensated leg root for reach diagnostics, but anchor IK before Core.
        Pose undo = undoPelvis[undoIndex];
        Vector3 leg3WorldPosition = undo.position + undo.rotation * leg3.GetPosition(stream);
        Vector3 leg1WorldPosition = leg1.GetPosition(stream);
        Vector3 leg2WorldPosition = leg2.GetPosition(stream);
        Vector3 footWorldPosition = undo.position + undo.rotation * foot.GetPosition(stream);
        rotations[0] = undo.rotation * leg3.GetRotation(stream);
        Vector3 lever = footWorldPosition - leg3WorldPosition;
        HorseFootTarget command = groundTargets[0];
        bool traceHint = command.traceHint && diagnosticHint.IsValid(stream);
        HorseBendTrace animated = default, compensated = default;
        Vector3 hintPosition = default;
        if (traceHint)
        {
            hintPosition = diagnosticHint.GetPosition(stream);
            compensated = ReadLegRotations(stream);
            compensated.Measure(leg1WorldPosition, leg2WorldPosition, leg3.GetPosition(stream), hintPosition);
            // Core moves the common ancestor, leaving local leg rotations unchanged.
            animated = compensated;
            animated.Measure(undo.position + undo.rotation * leg1WorldPosition,
                undo.position + undo.rotation * leg2WorldPosition, leg3WorldPosition, hintPosition);
        }
        Vector3 swingOffset = command.turnOffset;
        // Use the same correction for the hoof lever and the target rotation in this evaluation.
        Quaternion tilt = command.ApplyHeading(rotations[0], rotations[2]);
        Vector3 translation = command.translation;
        // Resolve the world anchor against this evaluation's hoof before Two Bone IK.
        Vector3 groundTargetPositionOffset = translation + (lever - tilt * lever);
        // Capture the contact height and orientation after terrain alignment on touchdown.
        var contact = debugSnapshots[0];
        bool hold = command.plantedBack && contact.plantedBack;
        if (hold)
        {
            tilt = contact.plantedRotation * Quaternion.Inverse(rotations[0]);
            translation = contact.plantedPoint - footWorldPosition;
            groundTargetPositionOffset = translation + (lever - tilt * lever);
        }
        float turnReachCut = 0f;
        Vector3 stepBeforeReach = Vector3.zero, stepAfterReach = Vector3.zero;
        Vector3 rootArm = legRoot.IsValid(stream) ? postCoreLeg1Position - legRoot.GetPosition(stream) : Vector3.zero;
        Quaternion localDelta = Quaternion.identity;
        float reachWeight = Mathf.Max(command.anchorWeight, Mathf.Clamp01(swingOffset.magnitude / 0.1f));
        if (reachWeight > 0f)
        {
            Vector3 deltaToAnchor = command.anchor - footWorldPosition - translation;
            Vector3 step = swingOffset + Vector3.ProjectOnPlane(deltaToAnchor, command.up) * command.anchorWeight;
            Vector3 baseReach = leg3WorldPosition + groundTargetPositionOffset - postCoreLeg1Position;
            float reach = Vector3.Distance(postCoreLeg1Position, leg2WorldPosition)
                        + Vector3.Distance(leg2WorldPosition, leg3.GetPosition(stream));
            reach = Mathf.Max(0f, reach - HorseFootTarget.ReachMargin * reachWeight);
            float limit = command.rootAngleLimit * reachWeight * Mathf.Clamp01(jobWeight.Get(stream));
            Vector3 target = baseReach + step;
            bool posing = command.backingPitch > 0f && limit > 0f && legRoot.IsValid(stream) && animatorRoot.IsValid(stream);
            Quaternion delta;
            if (posing)
            {
                // Pitch around the horse's right axis, regardless of mirrored local bone axes.
                Vector3 right = animatorRoot.GetRotation(stream) * Vector3.right;
                Quaternion poseDelta = Quaternion.AngleAxis(-command.backingPitch * Mathf.Clamp01(jobWeight.Get(stream)), right);
                Vector3 arm = poseDelta * rootArm;
                Vector3 remaining = target + (rootArm - arm);
                delta = HorseFootTarget.RootCorrection(arm, remaining, reach, limit) * poseDelta;
                // Keep the ordinary reach solution if the preferred pose would increase clipping.
                Vector3 residual = target + (rootArm - delta * rootArm);
                if (residual.sqrMagnitude > reach * reach + 1e-5f)
                {
                    Quaternion fallback = HorseFootTarget.RootCorrection(rootArm, target, reach, limit);
                    if ((target + (rootArm - fallback * rootArm)).sqrMagnitude < residual.sqrMagnitude)
                    {
                        delta = fallback;
                        posing = false;
                    }
                }
            }
            else
                delta = HorseFootTarget.RootCorrection(rootArm, target, reach, limit);
            if ((delta.x != 0f || delta.y != 0f || delta.z != 0f) && ikTarget.IsValid(stream))
            {
                Quaternion world = legRoot.GetRotation(stream);
                Quaternion local = legRoot.GetLocalRotation(stream);
                localDelta = Quaternion.Inverse(world) * delta * world;
                legRoot.SetLocalRotation(stream, local * localDelta);
                Vector3 shift = leg1.GetPosition(stream) - postCoreLeg1Position;
                float correctedDistanceSq = (baseReach + step - shift).sqrMagnitude;
                if ((posing && correctedDistanceSq <= reach * reach + 1e-5f) || correctedDistanceSq < target.sqrMagnitude)
                    baseReach -= shift;
                else
                {
                    legRoot.SetLocalRotation(stream, local);
                    localDelta = Quaternion.identity;
                }
            }
            stepBeforeReach = step;
            // Intersect the horizontal step with the reach sphere, preserving terrain height.
            if (!command.plantedBack && step.sqrMagnitude > 1e-8f && (baseReach + step).sqrMagnitude > reach * reach)
            {
                Vector3 direction = step.normalized;
                float available = HorseFootTarget.StepCapacity(baseReach, direction, reach);
                turnReachCut = Mathf.Max(0f, step.magnitude - available);
                step = direction * Mathf.Min(available, step.magnitude);
            }
            stepAfterReach = step;
            groundTargetPositionOffset += step;
        }
        // The rotated hoof lever cancels at the tip. Only lift the final hoof, never move its anchor.
        if (!hold && command.maxPenetrationLift > 0f)
        {
            float normalUp = Vector3.Dot(command.groundNormal, command.up);
            Vector3 hoof = footWorldPosition + translation + stepAfterReach;
            float depth = Vector3.Dot(command.groundPoint - hoof, command.groundNormal);
            if (depth > 0f && normalUp > 0.01f)
                groundTargetPositionOffset += command.up * Mathf.Min(depth / normalUp, command.maxPenetrationLift);
        }
        rotations[1] = undo.rotation * foot.GetRotation(stream);
        if (animatorRoot.IsValid(stream))
        {
            Vector3 rootPosition = animatorRoot.GetPosition(stream);
            Quaternion inverseRootRotation = Quaternion.Inverse(animatorRoot.GetRotation(stream));
            Vector3 rootScale = animatorRoot.GetLocalScale(stream);
            positions[0] = DivideVector3(inverseRootRotation * (leg3WorldPosition - rootPosition), rootScale);
            positions[1] = DivideVector3(inverseRootRotation * (footWorldPosition - rootPosition), rootScale);
        }
        else
        {
            positions[0] = leg3WorldPosition;
            positions[1] = footWorldPosition;
        }
        positions[3] = leg1WorldPosition;
        positions[4] = leg2WorldPosition;

        if (ikTarget.IsValid(stream))
        {
            if (legRootRotationOffsets.IsCreated)
                legRootRotationOffsets[0] = localDelta;

            float weight = jobWeight.Get(stream);
            Vector3 animatedTargetPosition = Vector3.Lerp(ikTarget.GetPosition(stream), leg3WorldPosition, weight);
            ikTarget.SetPosition(stream, animatedTargetPosition + groundTargetPositionOffset * weight);
            ikTarget.SetRotation(stream, Quaternion.Slerp(ikTarget.GetRotation(stream), tilt * rotations[0], weight));
            positions[2] = ikTarget.GetPosition(stream);
        }

        // Planning always needs the sampled reach, even with all tracing disabled.
        HorseFootPoseDebugSnapshot pose = default;
        if (command.tracePose)
        {
            pose = ReadAnimatedPose(stream, leg1);
            debugSnapshots[1] = ReadAnimatedPose(stream, leg2);
            debugSnapshots[2] = ReadAnimatedPose(stream, leg3);
            debugSnapshots[3] = ReadAnimatedPose(stream, foot);
        }
        pose.rootArm = rootArm;
        pose.animatedReach = leg3WorldPosition - postCoreLeg1Position;
        pose.hoofLever = lever;
        Vector3 preTwoBoneLeg1Position = leg1.GetPosition(stream);
        Vector3 preTwoBoneLeg2Position = leg2.GetPosition(stream);
        Vector3 preTwoBoneLeg3Position = leg3.GetPosition(stream);
        if (traceHint)
        {
            pose.hasHintTrace = true;
            pose.animated = animated;
            pose.compensated = compensated;
            pose.beforeIK = ReadLegRotations(stream);
            pose.beforeIK.Measure(preTwoBoneLeg1Position, preTwoBoneLeg2Position, preTwoBoneLeg3Position, hintPosition);
        }
        float upperLength = Vector3.Distance(preTwoBoneLeg1Position, preTwoBoneLeg2Position);
        float lowerLength = Vector3.Distance(preTwoBoneLeg2Position, preTwoBoneLeg3Position);
        pose.preTwoBoneMaxReach = upperLength + lowerLength;
        if (traceHint)
        {
            float distance = Vector3.Distance(preTwoBoneLeg1Position, ikTarget.GetPosition(stream));
            float along = (upperLength * upperLength - lowerLength * lowerLength + distance * distance)
                          / (2f * Mathf.Max(distance, 0.0001f));
            float targetBend = Mathf.Sqrt(Mathf.Max(0f, upperLength * upperLength - along * along));
            pose.hintWeight = frontHintWeight.Get(stream);
            pose.hintTargetRatio = targetBend / pose.preTwoBoneMaxReach;
        }
        if (command.renderContactWeight > 0f)
        {
            pose.renderContactWeight = command.renderContactWeight;
            pose.plantedBack = command.plantedBack;
            pose.plantedPoint = hold ? contact.plantedPoint : leg3WorldPosition + groundTargetPositionOffset + tilt * lever;
            pose.plantedRotation = hold ? contact.plantedRotation : tilt * rotations[0];
            if (command.plantedBack)
                pose.supportExcess = Mathf.Max(0f, Vector3.Distance(preTwoBoneLeg1Position,
                    leg3WorldPosition + groundTargetPositionOffset) - pose.preTwoBoneMaxReach);
            else
            {
                // Keep the stream height and lift. Fade horizontal reach clipping out at contact.
                pose.plantedPoint += Vector3.ProjectOnPlane(command.anchor - pose.plantedPoint, command.up);
                if (contact.plantedBack)
                {
                    pose.plantedPoint = command.anchor;
                    pose.plantedRotation = contact.plantedRotation;
                }
            }
        }
        if (command.traceTarget)
        {
            pose.postCoreLeg1Position = postCoreLeg1Position;
            pose.postCoreRequestedTargetDistance = Vector3.Distance(postCoreLeg1Position,
                leg3WorldPosition + groundTargetPositionOffset);
            pose.turnReachCut = turnReachCut;
            pose.stepBeforeReach = stepBeforeReach;
            pose.stepAfterReach = stepAfterReach;
            pose.turnProgress = command.turnProgress;
            pose.turnLift = command.turnLift;
            pose.preTwoBoneLeg1Position = preTwoBoneLeg1Position;
            pose.preTwoBoneTargetPosition = ikTarget.GetPosition(stream);
            pose.preTwoBoneTargetDistance = Vector3.Distance(preTwoBoneLeg1Position, pose.preTwoBoneTargetPosition);
            pose.preTwoBoneUpperLength = upperLength;
            pose.preTwoBoneLowerLength = lowerLength;
            pose.preTwoBoneReachExcess = Mathf.Max(0f, pose.preTwoBoneTargetDistance - pose.preTwoBoneMaxReach);
        }
        debugSnapshots[0] = pose;
    }

    private static Vector3 DivideVector3(Vector3 value, Vector3 divisor)
    {
        return new Vector3(
            divisor.x != 0f ? value.x / divisor.x : value.x,
            divisor.y != 0f ? value.y / divisor.y : value.y,
            divisor.z != 0f ? value.z / divisor.z : value.z);
    }

    private HorseBendTrace ReadLegRotations(AnimationStream stream) => new HorseBendTrace
    {
        root = legRoot.IsValid(stream) ? legRoot.GetLocalRotation(stream) : Quaternion.identity,
        upper = leg1.GetLocalRotation(stream), middle = leg2.GetLocalRotation(stream),
        tip = leg3.GetLocalRotation(stream)
    };

    private static HorseFootPoseDebugSnapshot ReadAnimatedPose(AnimationStream stream, TransformStreamHandle bone)
    {
        if (!bone.IsValid(stream))
            return new HorseFootPoseDebugSnapshot { handleValid = 0 };

        Vector3 position = bone.GetLocalPosition(stream);
        Quaternion rotation = bone.GetLocalRotation(stream);
        return new HorseFootPoseDebugSnapshot
        {
            beforePosition = position,
            beforeRotation = rotation,
            afterPosition = position,
            afterRotation = rotation,
            handleValid = 1
        };
    }
}

public class HorseFootPoseReaderJobBinder : AnimationJobBinder<HorseFootPoseReaderJob, HorseFootPoseReaderData>
{
    public override HorseFootPoseReaderJob Create(Animator animator, ref HorseFootPoseReaderData data, Component component)
    {
        var reader = (HorseFootPoseReader)component;
        reader.InitializeOutput();
        var core = reader.GetComponentInParent<HorsePelvisConstraint>();
        bool useCore = core && core.isActiveAndEnabled && core.data.Pelvis &&
                       data.Leg3.IsChildOf(core.data.Pelvis) && data.Foot.IsChildOf(core.data.Pelvis);
        NativeArray<Pose> undo;
        if (useCore)
        {
            core.Initialize();
            undo = core.UndoPelvis;
        }
        else
        {
            undo = new NativeArray<Pose>(1, Allocator.Persistent);
            undo[0] = Pose.identity;
        }

        var job = new HorseFootPoseReaderJob
        {
            leg1 = animator.BindStreamTransform(data.Leg1),
            leg2 = animator.BindStreamTransform(data.Leg2),
            leg3 = animator.BindStreamTransform(data.Leg3),
            legRoot = animator.BindStreamTransform(data.LegRoot),
            foot = animator.BindStreamTransform(data.Foot),
            ikTarget = animator.BindStreamTransform(data.IKTarget),
            animatorRoot = animator.BindStreamTransform(animator.transform),
            undoPelvis = undo,
            undoIndex = useCore && core.data.Body && data.Foot.IsChildOf(core.data.Body) ? 1 : 0,
            ownsIdentityPose = !useCore,
            positions = reader.Output,
            groundTargets = reader.GroundTargets,
            legRootRotationOffsets = reader.LegRootRotationOffsets,
            rotations = reader.Rotations,
            debugSnapshots = reader.DebugSnapshots,
            processCallCount = reader.ProcessCallCount,
            poseElapsedTime = reader.PoseElapsedTime
        };

        var ground = reader.GetComponentInParent<HorseGroundFootIK>();
        var ik = reader.IKConstraint;
        if (ground && ground.IsFrontFoot(reader) && ik && ik.data.hint)
        {
            ITwoBoneIKConstraintData binding = ik.data;
            job.frontHintWeight = FloatProperty.Bind(animator, ik, binding.hintWeightFloatProperty);
            job.diagnosticHint = animator.BindStreamTransform(ik.data.hint);
        }
        return job;
    }

    public override void Destroy(HorseFootPoseReaderJob job)
    {
        if (job.ownsIdentityPose && job.undoPelvis.IsCreated)
            job.undoPelvis.Dispose();
        if (job.positions.IsCreated)
            job.positions.Dispose();
        if (job.groundTargets.IsCreated)
            job.groundTargets.Dispose();
        if (job.legRootRotationOffsets.IsCreated)
            job.legRootRotationOffsets.Dispose();
        if (job.rotations.IsCreated)
            job.rotations.Dispose();
        if (job.debugSnapshots.IsCreated)
            job.debugSnapshots.Dispose();
        if (job.processCallCount.IsCreated)
            job.processCallCount.Dispose();
        if (job.poseElapsedTime.IsCreated)
            job.poseElapsedTime.Dispose();
    }
}

[AddComponentMenu("Animation Rigging/Horse Foot Pose Reader")]
public class HorseFootPoseReader : RigConstraint<HorseFootPoseReaderJob, HorseFootPoseReaderData, HorseFootPoseReaderJobBinder>
{
    private NativeArray<Vector3> output;
    private NativeArray<HorseFootTarget> groundTargets;
    private NativeArray<Quaternion> legRootRotationOffsets;
    private NativeArray<Quaternion> rotations;
    private NativeArray<HorseFootPoseDebugSnapshot> debugSnapshots;
    private NativeArray<int> processCallCount;
    private NativeArray<float> poseElapsedTime;
    private float nextSampleDiagnosticTime;
    private float nextPoseDiagnosticTime;
    private float nextTargetTimingDiagnosticTime;
    private int targetWriteFrame = -1;
    private HorseGroundFootIK debugController;
    private TwoBoneIKConstraint ikConstraint;
    private Transform animationRoot;

    internal NativeArray<Vector3> Output => output;
    internal NativeArray<HorseFootTarget> GroundTargets => groundTargets;
    internal NativeArray<Quaternion> LegRootRotationOffsets => legRootRotationOffsets;
    internal NativeArray<Quaternion> Rotations => rotations;
    internal NativeArray<HorseFootPoseDebugSnapshot> DebugSnapshots => debugSnapshots;
    internal NativeArray<int> ProcessCallCount => processCallCount;
    internal NativeArray<float> PoseElapsedTime => poseElapsedTime;

    public Transform Leg3Transform => data.Leg3;
    public Transform LegRootTransform => data.LegRoot;
    public Transform Leg1Transform => data.Leg1;
    public Transform Leg2Transform => data.Leg2;
    public Transform FootTransform => data.Foot;
    public Transform IKTarget => data.IKTarget;
    internal Transform AnimationRoot
    {
        get
        {
            if (!animationRoot)
            {
                Animator animator = GetComponentInParent<Animator>();
                if (animator)
                    animationRoot = animator.transform;
            }
            return animationRoot;
        }
    }
    public TwoBoneIKConstraint IKConstraint
    {
        get
        {
            if (!ikConstraint && data.IKTarget)
                ikConstraint = data.IKTarget.GetComponent<TwoBoneIKConstraint>();
            return ikConstraint;
        }
    }
    public bool HasSampledPose => processCallCount.IsCreated && processCallCount[0] > 0;
    public int SampledPoseVersion => HasSampledPose ? processCallCount[0] : -1;
    public float SampledPoseTime => poseElapsedTime.IsCreated ? poseElapsedTime[0] : 0f;
    public Vector3 SampledLeg3Position => HasSampledPose
        ? (AnimationRoot ? AnimationRoot.TransformPoint(output[0]) : output[0])
        : data.Leg3.position;
    public Vector3 SampledLeg1Position => HasSampledPose && output.Length > 3
        ? output[3]
        : data.Leg1.position;
    public Vector3 SampledLeg2Position => HasSampledPose && output.Length > 4
        ? output[4]
        : data.Leg2.position;
    public Vector3 SampledFootPosition => HasSampledPose
        ? (AnimationRoot ? AnimationRoot.TransformPoint(output[1]) : output[1])
        : data.Foot.position;
    public Quaternion SampledLeg3Rotation => HasSampledPose && rotations.IsCreated
        ? rotations[0]
        : data.Leg3.rotation;
    public Vector3 AnimationJobIKTargetPosition => output.IsCreated ? output[2] : Vector3.zero;
    public Quaternion AnimationJobLegRootRotationOffset => legRootRotationOffsets.IsCreated
        ? legRootRotationOffsets[0]
        : Quaternion.identity;

    private HorseGroundFootIK DebugController
    {
        get
        {
            if (!debugController)
                debugController = GetComponentInParent<HorseGroundFootIK>();
            return debugController;
        }
    }

    private bool DebugOnPoseReader => DebugController && DebugController.DebugOnPoseReader;
    private bool DebugOnFootIKTarget => DebugController && DebugController.DebugOnFootIKTarget;
    private bool GizmosOnPoseReader => DebugController && DebugController.GizmosOnPoseReader;

    internal void InitializeOutput()
    {
        if (output.IsCreated && output.Length != 5)
            output.Dispose();
        if (!output.IsCreated)
            output = new NativeArray<Vector3>(5, Allocator.Persistent);
        if (!groundTargets.IsCreated)
            groundTargets = new NativeArray<HorseFootTarget>(1, Allocator.Persistent);
        groundTargets[0] = default;
        if (!legRootRotationOffsets.IsCreated)
        {
            legRootRotationOffsets = new NativeArray<Quaternion>(1, Allocator.Persistent);
            legRootRotationOffsets[0] = Quaternion.identity;
        }
        if (rotations.IsCreated && rotations.Length != 3)
            rotations.Dispose();
        if (!rotations.IsCreated)
            rotations = new NativeArray<Quaternion>(3, Allocator.Persistent);
        if (!debugSnapshots.IsCreated)
            debugSnapshots = new NativeArray<HorseFootPoseDebugSnapshot>(4, Allocator.Persistent);
        if (processCallCount.IsCreated && processCallCount.Length != 3)
            processCallCount.Dispose();
        if (!processCallCount.IsCreated)
            processCallCount = new NativeArray<int>(3, Allocator.Persistent);
        if (!poseElapsedTime.IsCreated)
        {
            poseElapsedTime = new NativeArray<float>(1, Allocator.Persistent);
            poseElapsedTime[0] = 0f;
        }

        output[2] = data.IKTarget.position;
        rotations[2] = Quaternion.identity;
    }

    internal void SetGroundIKTarget(HorseFootTarget command)
    {
        if (!groundTargets.IsCreated)
            return;

        groundTargets[0] = command;
        if (processCallCount.IsCreated)
            processCallCount[1]++;
        targetWriteFrame = Time.frameCount;
    }

    internal void SetGroundIKTargetRotation(Quaternion rotation)
    {
        if (rotations.IsCreated)
            rotations[2] = rotation;
    }

    private void OnEnable()
    {
        if (DebugOnPoseReader)
            Debug.Log($"[HorseFootPoseReader:{name}#{GetInstanceID()}] OnEnable, active={isActiveAndEnabled}, " +
                      $"dataValid={IsValid()}, bindings=[leg1={(data.Leg1 ? data.Leg1.name : "null")}, " +
                      $"leg2={(data.Leg2 ? data.Leg2.name : "null")}, leg3={(data.Leg3 ? data.Leg3.name : "null")}, " +
                      $"legRoot={(data.LegRoot ? data.LegRoot.name : "null")}, " +
                      $"foot={(data.Foot ? data.Foot.name : "null")}, " +
                      $"ikTarget={(data.IKTarget ? data.IKTarget.name : "null")}]", this);
    }

    private void LateUpdate()
    {
        if (DebugOnFootIKTarget && Time.unscaledTime >= nextTargetTimingDiagnosticTime)
        {
            nextTargetTimingDiagnosticTime = Time.unscaledTime + 0.5f;
            int writtenVersion = processCallCount.IsCreated ? processCallCount[1] : -1;
            int consumedVersion = processCallCount.IsCreated ? processCallCount[2] : -1;
            int timingJobCalls = processCallCount.IsCreated ? processCallCount[0] : -1;
            float tipError = data.Leg3 && data.IKTarget
                ? Vector3.Distance(data.Leg3.position, data.IKTarget.position)
                : float.NaN;
            float upperLength = data.Leg1 && data.Leg2
                ? Vector3.Distance(data.Leg1.position, data.Leg2.position)
                : float.NaN;
            float lowerLength = data.Leg2 && data.Leg3
                ? Vector3.Distance(data.Leg2.position, data.Leg3.position)
                : float.NaN;
            float targetDistance = data.Leg1 && data.IKTarget
                ? Vector3.Distance(data.Leg1.position, data.IKTarget.position)
                : float.NaN;
            float minReach = Mathf.Abs(upperLength - lowerLength);
            float maxReach = upperLength + lowerLength;
            bool targetReachable = targetDistance >= minReach && targetDistance <= maxReach;
            float solverWeight = IKConstraint ? IKConstraint.weight : float.NaN;
            HorseFootPoseDebugSnapshot streamReach = debugSnapshots.IsCreated
                ? debugSnapshots[0]
                : default;
            Debug.Log($"[HorseFootIK Timing:{name}#{GetInstanceID()}] frame={Time.frameCount}, " +
                      $"targetWriteVersion={writtenVersion}, jobConsumedVersion={consumedVersion}, " +
                      $"jobCalls={timingJobCalls}, targetWriteFrame={targetWriteFrame}, " +
                      $"targetStream={(output.IsCreated ? output[2].ToString("F3") : "n/a")}, " +
                      $"targetScene={(data.IKTarget ? data.IKTarget.position.ToString("F3") : "missing")}, " +
                      $"legRootScene={(data.LegRoot ? data.LegRoot.position.ToString("F3") : "missing")}, " +
                      $"leg1Scene={(data.Leg1 ? data.Leg1.position.ToString("F3") : "missing")}, " +
                      $"leg2Scene={(data.Leg2 ? data.Leg2.position.ToString("F3") : "missing")}, " +
                      $"leg3Scene={(data.Leg3 ? data.Leg3.position.ToString("F3") : "missing")}, " +
                      $"upperLength={upperLength:F3}m, lowerLength={lowerLength:F3}m, " +
                      $"targetDistance={targetDistance:F3}m, reachRange={minReach:F3}-{maxReach:F3}m, " +
                      $"targetReachable={targetReachable}, solverWeight={solverWeight:F2}, " +
                      $"postCoreLeg1={streamReach.postCoreLeg1Position:F3}, " +
                      $"postCoreRequestedReach={streamReach.postCoreRequestedTargetDistance:F3}m, " +
                      $"preTwoBoneLeg1={streamReach.preTwoBoneLeg1Position:F3}, " +
                      $"preTwoBoneTarget={streamReach.preTwoBoneTargetPosition:F3}, " +
                      $"preTwoBoneReach={streamReach.preTwoBoneTargetDistance:F3}/" +
                      $"{streamReach.preTwoBoneMaxReach:F3}m, " +
                      $"preTwoBoneReachExcess={streamReach.preTwoBoneReachExcess:F3}m, " +
                      $"legRootRotation={Quaternion.Angle(Quaternion.identity, AnimationJobLegRootRotationOffset):F1}deg, " +
                      $"tipTargetError={tipError:F4}m, {GetRigBuilderState()}", this);
        }

        if (DebugOnPoseReader && Time.unscaledTime >= nextSampleDiagnosticTime)
        {
            nextSampleDiagnosticTime = Time.unscaledTime + 1f;
            Debug.Log($"[HorseFootPoseReader:{name}#{GetInstanceID()}] samples: " +
                      $"leg3={SampledLeg3Position:F3}, foot={SampledFootPosition:F3}, " +
                      $"ikTarget={(output.IsCreated ? output[2].ToString("F3") : "not initialized")}", this);
        }

        if (!DebugOnPoseReader || Time.unscaledTime < nextPoseDiagnosticTime) return;
        nextPoseDiagnosticTime = Time.unscaledTime + 0.5f;

        int calls = processCallCount.IsCreated ? processCallCount[0] : -1;
        string poseInfo = debugSnapshots.IsCreated
            ? $"Leg1 {FormatPose(0, data.Leg1)}, Leg2 {FormatPose(1, data.Leg2)}, " +
              $"Leg3 {FormatPose(2, data.Leg3)}, Foot {FormatPose(3, data.Foot)}"
            : "poseSnapshots=<not initialized>";

        Debug.Log($"[HorseFootPoseReader:{name}#{GetInstanceID()}] LateUpdate=running, " +
                  $"active={isActiveAndEnabled}, outputCreated={output.IsCreated}, dataValid={IsValid()}, " +
                  $"rigBuilder={GetRigBuilderState()}, calls={calls}, " +
                  $"ikTargetStream={(output.IsCreated ? output[2].ToString("F3") : "n/a")}, " +
                  $"ikTargetScene={(data.IKTarget ? data.IKTarget.position.ToString("F3") : "missing")}, " +
                  $"{poseInfo}", this);
    }

    private string GetRigBuilderState()
    {
        Rig rig = GetComponentInParent<Rig>();
        RigBuilder builder = GetComponentInParent<RigBuilder>();
        if (!rig) return "Rig=<missing>";
        if (!builder) return "RigBuilder=<missing>";

        for (int i = 0; i < builder.layers.Count; i++)
        {
            RigLayer layer = builder.layers[i];
            if (layer.rig != rig) continue;

            int constraintCount = layer.constraints != null ? layer.constraints.Length : 0;
            return $"rig={rig.name}, graphValid={builder.graph.IsValid()}, layerFound=True, layerIndex={i}, active={layer.active}, " +
                   $"initialized={layer.isInitialized}, constraints={constraintCount}";
        }

        return $"graphValid={builder.graph.IsValid()}, layerFound=False, layers={builder.layers.Count}";
    }

    private string FormatPose(int index, Transform bone)
    {
        HorseFootPoseDebugSnapshot pose = debugSnapshots[index];
        if (!bone) return "missing-transform";

        float positionDelta = Vector3.Distance(pose.afterPosition, bone.localPosition);
        float rotationDelta = Quaternion.Angle(pose.afterRotation, bone.localRotation);
        return $"valid={pose.handleValid}, anim=({pose.beforePosition:F3},{pose.beforeRotation.eulerAngles:F1}), " +
               $"job=({pose.afterPosition:F3},{pose.afterRotation.eulerAngles:F1}), " +
               $"scene=({bone.localPosition:F3},{bone.localRotation.eulerAngles:F1}), " +
               $"delta=({positionDelta:F3}m,{rotationDelta:F1}deg)";
    }

    private void OnDrawGizmos()
    {
        if (!GizmosOnPoseReader) return;

        Gizmos.color = Color.cyan;
        Gizmos.DrawSphere(Application.isPlaying && HasSampledPose
            ? SampledLeg3Position
            : data.Leg3 ? data.Leg3.position : Vector3.zero, 0.035f);
        Gizmos.color = Color.magenta;
        Gizmos.DrawSphere(Application.isPlaying && HasSampledPose
            ? SampledFootPosition
            : data.Foot ? data.Foot.position : Vector3.zero, 0.035f);
    }
}
