using UnityEngine;
using UnityEngine.Animations.Rigging;
using KinematicCharacterController;

[DefaultExecutionOrder(11000)]
public class HorseBodyController : MonoBehaviour
{
    [SerializeField] private Horse player;
    [SerializeField] private Transform modelRoot;
    [SerializeField, Tooltip("Common skeleton root used as the pelvis compensation pivot for this imported rig.")]
    private Transform pelvisRoot;
    [SerializeField] private HorsePelvisConstraint pelvisConstraint;
    [SerializeField] private HorseGroundFootIK groundFootIK;
    [SerializeField, Min(0f)] private float groundRotationRatio = 5f;
    [SerializeField, Min(0f)] private float maxRotationAngle = 45f;
    [SerializeField, Min(0f)] private float pelvisRotationRatio = 5f;
    [SerializeField, Range(0f, 30f)] private float maxPelvisRotationAngle = 15f;
    [SerializeField, Min(0f), Tooltip("Pelvis height response, using FinalIK-style deltaTime * speed interpolation.")] private float groundHeightSharpness = 5f;
    [SerializeField, Min(0f)] private float maxGroundHeightOffset = 0.5f;
    [SerializeField] private bool debugBodyPitch;
    [SerializeField] private bool debugBodyHeight;
    [SerializeField, Min(0.1f)] private float bodyPitchDebugInterval = 0.25f;
    [SerializeField, Min(0f)] private float bodyPitchJumpLogThreshold = 2f;
    [SerializeField, Min(0.1f)] private float bodyHeightDebugInterval = 0.25f;

    private KinematicCharacterMotor motor;
    private Vector3 baseModelRootLocalPosition;
    private Vector3 basePelvisLocalPosition;
    private Quaternion basePelvisLocalRotation;
    private float pitchAngle;
    internal float BodyPitch => pitchAngle;
    private float bodyHeightOffset;
    private Vector3 backingMotion;
    private float backingPosture, postureReturnRate;
    private HorseHeadController headController;
    private float pelvisPitchAngle;
    private float nextBodyPitchDebugTime;
    private float previousDebugPitchAngle;
    private bool hasPreviousDebugPitch;
    private float nextBodyHeightDebugTime;
    private int bodyHeightSourceFrame;
    private float bodyHeightRequestedTarget;
    private float bodyHeightFilteredOffset;
    private Vector3 bodyHeightCommandedOffset;
    private bool bodyHeightAdjustmentAllowed;
    private bool hasBodyHeightCandidate;
    private HorseGroundFootIK.BodyHeightOffsetDiagnostics bodyHeightDiagnostics;

    private void Start()
    {
        if (player)
        {
            motor = player.kcc;
            headController = player.GetComponentInChildren<HorseHeadController>(true);
            if (!groundFootIK)
                groundFootIK = player.GetComponentInChildren<HorseGroundFootIK>(true);
        }

        if (modelRoot)
            baseModelRootLocalPosition = modelRoot.localPosition;
        if (pelvisRoot)
        {
            basePelvisLocalPosition = pelvisRoot.localPosition;
            basePelvisLocalRotation = pelvisRoot.localRotation;
        }
    }

    private void FixedUpdate()
    {
        if (!player || !modelRoot || !motor)
            return;

        Quaternion currentRotation = player.shareRotation;
        Vector3 characterUp = player.transform.up;
        Vector3 currentForward = player.transform.forward;
        Vector3 flatForward = Vector3.ProjectOnPlane(currentForward, characterUp).normalized;
        Vector3 currentRight = Vector3.Cross(characterUp, flatForward).normalized;
        float blend = Mathf.Clamp01(Time.fixedDeltaTime * groundRotationRatio);

        var grounding = motor.GroundingStatus;
        Vector3 supportPoint = Vector3.zero;
        Vector3 slopeForward = Vector3.zero;
        bool hasFootFrame = groundFootIK &&
                            groundFootIK.TryGetBodyGroundFrame(out supportPoint, out slopeForward);
        bool hasGroundContext = grounding.FoundAnyGround || player.HasGroundingGrace || player.IsBlockedBySteepSlope;
        bool isAirborneState = player.stateMachine != null &&
                               (player.stateMachine.currentState == player.jumpState ||
                                player.stateMachine.currentState == player.airState);
        float targetPitchAngle = hasFootFrame && hasGroundContext
            ? Vector3.SignedAngle(currentForward, slopeForward, currentRight)
            : 0f;

        pitchAngle = Mathf.Clamp(Mathf.LerpAngle(pitchAngle, targetPitchAngle, blend),
            -maxRotationAngle, maxRotationAngle);
        float pitchDelta = hasPreviousDebugPitch ? Mathf.DeltaAngle(previousDebugPitchAngle, pitchAngle) : 0f;
        bool pitchJump = hasPreviousDebugPitch && Mathf.Abs(pitchDelta) >= bodyPitchJumpLogThreshold;
        previousDebugPitchAngle = pitchAngle;
        hasPreviousDebugPitch = true;

        currentRotation = Quaternion.AngleAxis(pitchAngle, currentRight) * currentRotation;
        modelRoot.localRotation = Quaternion.Inverse(player.transform.rotation) * currentRotation;

        float targetPelvisPitch = 0f;
        if (hasGroundContext && !isAirborneState && groundFootIK &&
            groundFootIK.TryGetBodyPelvisPitch(out float groundedPelvisPitch))
            targetPelvisPitch = groundedPelvisPitch;
        targetPelvisPitch = Mathf.Clamp(targetPelvisPitch, -maxPelvisRotationAngle,
            maxPelvisRotationAngle);
        pelvisPitchAngle = Mathf.LerpAngle(pelvisPitchAngle, targetPelvisPitch,
            Mathf.Clamp01(Time.fixedDeltaTime * pelvisRotationRatio));


        if (debugBodyPitch && (pitchJump || Time.unscaledTime >= nextBodyPitchDebugTime))
        {
            nextBodyPitchDebugTime = Time.unscaledTime + bodyPitchDebugInterval;
            Debug.Log($"[HorseBodyPitch:{name}] frame={Time.frameCount}, " +
                      $"foundAnyGround={grounding.FoundAnyGround}, stable={grounding.IsStableOnGround}, " +
                      $"groundNormal={grounding.GroundNormal:F3}, grace={player.HasGroundingGrace}, " +
                      $"blockedBySteepSlope={player.IsBlockedBySteepSlope}, airborne={isAirborneState}, " +
                      $"hasFootFrame={hasFootFrame}, targetPitch={targetPitchAngle:F2}, pitch={pitchAngle:F2}, pitchDelta={pitchDelta:F2}, " +
                      $"modelLocalRotation={modelRoot.localEulerAngles:F2}, jumpDetected={pitchJump}", this);
        }

        bool heightAdjustmentAllowed = hasGroundContext && !isAirborneState &&
                                       player.stateMachine != null;
        bool hasBodyHeightCandidate = false;
        float groundedHeightOffset = 0f;
        HorseGroundFootIK.BodyHeightOffsetDiagnostics heightDiagnostics = default;
        if ((heightAdjustmentAllowed || debugBodyHeight) && groundFootIK)
            hasBodyHeightCandidate = groundFootIK.TryGetBodyHeightOffset(maxGroundHeightOffset,
                out groundedHeightOffset, out heightDiagnostics);

        float targetHeightOffset = bodyHeightOffset;
        if (!heightAdjustmentAllowed || !hasBodyHeightCandidate)
            targetHeightOffset = 0f;
        else
            targetHeightOffset = groundedHeightOffset;

        float heightBlend = Mathf.Clamp01(Time.fixedDeltaTime * groundHeightSharpness);
        bodyHeightOffset = Mathf.Lerp(bodyHeightOffset, targetHeightOffset, heightBlend);
        // Keep gait motion out of the terrain height filter and its feedback.
        Vector3 motion = heightAdjustmentAllowed && groundFootIK && groundFootIK.isActiveAndEnabled
            ? groundFootIK.BackingMotion : Vector3.zero;
        backingMotion = Vector3.Lerp(backingMotion, motion, Mathf.Clamp01(Time.fixedDeltaTime * 25f));
        // Flex Core and Body in opposite directions while keeping terrain pitch independent.
        float reverseWeight = heightAdjustmentAllowed && player.IsStableGrounded
            ? HorseLocomotionFootController.BackingWeight(player.horizontalSpeed / player.RigScale) : 0f;
        bool returning = reverseWeight < backingPosture && heightAdjustmentAllowed && player.IsStableGrounded;
        backingPosture = Mathf.MoveTowards(backingPosture, reverseWeight,
            (returning ? postureReturnRate : 5f) * Time.fixedDeltaTime);
        if (!returning) postureReturnRate = backingPosture / 0.6f;
        float appliedPitch = Mathf.Clamp(pelvisPitchAngle + 3f * backingPosture + 0.8f * backingMotion.z,
            -maxPelvisRotationAngle, maxPelvisRotationAngle);
        float rigScale = player.RigScale;
        Vector3 worldBodyOffset = characterUp * (bodyHeightOffset + rigScale * (0.03f * backingMotion.y - 0.045f * backingPosture))
            + currentRight * (0.015f * rigScale * backingMotion.x);
        Quaternion bodyRotation = Quaternion.AngleAxis(-backingMotion.x, flatForward)
            * Quaternion.AngleAxis(appliedPitch, currentRight);
        bodyHeightSourceFrame = Time.frameCount;
        bodyHeightRequestedTarget = targetHeightOffset;
        bodyHeightFilteredOffset = bodyHeightOffset;
        bodyHeightCommandedOffset = worldBodyOffset;
        bodyHeightAdjustmentAllowed = heightAdjustmentAllowed;
        this.hasBodyHeightCandidate = hasBodyHeightCandidate;
        bodyHeightDiagnostics = heightDiagnostics;
        if (pelvisConstraint)
        {
            pelvisConstraint.SetCompensation(worldBodyOffset,
                bodyRotation, currentRight, backingPosture, characterUp,
                headController ? headController.BackingLookYaw : 0f);
        }
        else if (pelvisRoot)
        {
            Transform bodyPoseParent = pelvisRoot.parent;
            Vector3 parentRight = bodyPoseParent
                ? bodyPoseParent.InverseTransformDirection(currentRight).normalized
                : currentRight;
            pelvisRoot.localRotation = Quaternion.AngleAxis(pelvisPitchAngle, parentRight) *
                                       basePelvisLocalRotation;
            pelvisRoot.localPosition = basePelvisLocalPosition +
                                       (bodyPoseParent ? bodyPoseParent.InverseTransformVector(worldBodyOffset) : worldBodyOffset);
        }
        else
        {
            modelRoot.localPosition = baseModelRootLocalPosition +
                                      (modelRoot.parent ? modelRoot.parent.InverseTransformVector(worldBodyOffset) : worldBodyOffset);
        }

    }

    private void LateUpdate()
    {
        if (!debugBodyHeight || Time.unscaledTime < nextBodyHeightDebugTime)
            return;

        nextBodyHeightDebugTime = Time.unscaledTime + bodyHeightDebugInterval;
        Rig pelvisRig = pelvisConstraint ? pelvisConstraint.GetComponent<Rig>() : null;
        HorseGroundFootIK.BodyHeightOffsetDiagnostics d = bodyHeightDiagnostics;
        Debug.Log($"[HorseBodyHeight:{name}] frame={Time.frameCount}, fixedSourceFrame={bodyHeightSourceFrame}, " +
                  $"groundAllowed={bodyHeightAdjustmentAllowed}, hasFootHeightCandidate={hasBodyHeightCandidate}, " +
                  $"footOffsets=[{FormatFootOffset(d, 0)},{FormatFootOffset(d, 1)},{FormatFootOffset(d, 2)},{FormatFootOffset(d, 3)}], " +
                  $"validMask=0x{d.validMask:X}, pelvisSourceMask=0x{d.pelvisSourceMask:X}, " +
                  $"maxPelvisFootOffset={d.maximumOffset:F4}, minPelvisFootOffset={d.minimumOffset:F4}, " +
                  $"lowerContribution={d.lowerContribution:F4}, liftContribution={d.liftContribution:F4}, " +
                  $"unclampedHeightTarget={d.unclampedTarget:F4}, clampedHeightTarget={d.clampedTarget:F4}, " +
                  $"selectedHeightTarget={bodyHeightRequestedTarget:F4}, filteredHeightOffset={bodyHeightFilteredOffset:F4}, " +
                  $"commandedWorldOffset={bodyHeightCommandedOffset:F4}, " +
                  $"constraintWeight={(pelvisConstraint ? pelvisConstraint.weight : 0f):F3}, " +
                  $"rigWeight={(pelvisRig ? pelvisRig.weight : 0f):F3}, " +
                  $"jobAppliedWeight={(pelvisConstraint ? pelvisConstraint.LastAppliedWeight : 0f):F3}, " +
                  $"jobAppliedWorldOffset={(pelvisConstraint ? pelvisConstraint.LastAppliedPositionOffset : Vector3.zero):F4}, " +
                  $"coreWorldPosition={(pelvisRoot ? pelvisRoot.position.ToString("F3") : "missing")}", this);
    }

    private static string FormatFootOffset(HorseGroundFootIK.BodyHeightOffsetDiagnostics diagnostics, int index)
    {
        return (diagnostics.validMask & (1 << index)) != 0
            ? diagnostics.footOffsets[index].ToString("F4")
            : "n/a";
    }

}
