using UnityEngine;
using KinematicCharacterController;

[DefaultExecutionOrder(11000)]
public class HorseBodyController : MonoBehaviour
{
    [SerializeField] private Horse player;
    [SerializeField] private Transform modelRoot;
    [SerializeField, Tooltip("Common skeleton root used as the pelvis compensation pivot for this imported rig.")]
    private Transform pelvisRoot;
    [SerializeField] private HorseGroundFootIK groundFootIK;
    [SerializeField, Min(0f)] private float groundRotationRatio = 5f;
    [SerializeField, Min(0f)] private float maxRotationAngle = 45f;
    [SerializeField, Min(0f)] private float pelvisRotationRatio = 5f;
    [SerializeField, Range(0f, 30f)] private float maxPelvisRotationAngle = 15f;
    [SerializeField, Min(0f), Tooltip("Pelvis height response, using FinalIK-style deltaTime * speed interpolation.")] private float groundHeightSharpness = 5f;
    [SerializeField, Min(0f)] private float maxGroundHeightOffset = 0.5f;
    [SerializeField] private bool debugBodyPitch;
    [SerializeField, Min(0.1f)] private float bodyPitchDebugInterval = 0.25f;
    [SerializeField, Min(0f)] private float bodyPitchJumpLogThreshold = 2f;

    private KinematicCharacterMotor motor;
    private Vector3 baseModelRootLocalPosition;
    private Vector3 basePelvisLocalPosition;
    private Quaternion basePelvisLocalRotation;
    private Vector3 lastGroundNormal = Vector3.up;
    private bool hasGroundNormal;
    private float pitchAngle;
    private float bodyHeightOffset;
    private float pelvisPitchAngle;
    private float nextBodyPitchDebugTime;
    private float previousDebugPitchAngle;
    private bool hasPreviousDebugPitch;

    private void Start()
    {
        if (player)
        {
            motor = player.kcc;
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
        if (grounding.FoundAnyGround && grounding.GroundNormal.sqrMagnitude > 0.0001f)
        {
            lastGroundNormal = grounding.GroundNormal.normalized;
            hasGroundNormal = true;
        }

        Vector3 supportPoint = Vector3.zero;
        Vector3 slopeForward = Vector3.zero;
        bool hasFootFrame = groundFootIK &&
                            groundFootIK.TryGetBodyGroundFrame(out supportPoint, out slopeForward);
        bool hasGroundContext = grounding.FoundAnyGround || player.HasGroundingGrace || player.IsBlockedBySteepSlope;
        bool isAirborneState = player.stateMachine != null &&
                               (player.stateMachine.currentState == player.jumpState ||
                                player.stateMachine.currentState == player.airState);
        float targetPitchAngle;

        if (hasFootFrame && hasGroundContext)
        {
            targetPitchAngle = Vector3.SignedAngle(currentForward, slopeForward, currentRight);
            lastGroundNormal = Vector3.Cross(slopeForward, currentRight).normalized;
            hasGroundNormal = true;
        }
        else if (grounding.FoundAnyGround && hasGroundNormal)
        {
            targetPitchAngle = GetPitchFromNormal(lastGroundNormal, flatForward, currentForward,
                currentRight, characterUp);
        }
        else if ((player.HasGroundingGrace || player.IsBlockedBySteepSlope) && hasGroundNormal)
        {
            targetPitchAngle = GetPitchFromNormal(lastGroundNormal, flatForward, currentForward,
                currentRight, characterUp);
        }
        else
        {
            targetPitchAngle = Vector3.SignedAngle(currentForward, flatForward, currentRight);
        }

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

        if (pelvisRoot)
        {
            Transform bodyPoseParent = pelvisRoot.parent;
            Vector3 parentRight = bodyPoseParent
                ? bodyPoseParent.InverseTransformDirection(currentRight).normalized
                : currentRight;
            pelvisRoot.localRotation = Quaternion.AngleAxis(pelvisPitchAngle, parentRight) *
                                       basePelvisLocalRotation;
        }

        if (debugBodyPitch && (pitchJump || Time.unscaledTime >= nextBodyPitchDebugTime))
        {
            nextBodyPitchDebugTime = Time.unscaledTime + bodyPitchDebugInterval;
            Debug.Log($"[HorseBodyPitch:{name}] frame={Time.frameCount}, " +
                      $"foundAnyGround={grounding.FoundAnyGround}, stable={grounding.IsStableOnGround}, " +
                      $"groundNormal={grounding.GroundNormal:F3}, grace={player.HasGroundingGrace}, " +
                      $"blockedBySteepSlope={player.IsBlockedBySteepSlope}, airborne={isAirborneState}, " +
                      $"targetPitch={targetPitchAngle:F2}, pitch={pitchAngle:F2}, pitchDelta={pitchDelta:F2}, " +
                      $"modelLocalRotation={modelRoot.localEulerAngles:F2}, jumpDetected={pitchJump}", this);
        }

        float targetHeightOffset = bodyHeightOffset;
        bool heightAdjustmentAllowed = hasGroundContext && !isAirborneState &&
                                       player.stateMachine != null;
        if (!heightAdjustmentAllowed)
            targetHeightOffset = 0f;
        else if (groundFootIK && groundFootIK.TryGetBodyHeightOffset(
                     maxGroundHeightOffset, out float groundedHeightOffset))
            targetHeightOffset = groundedHeightOffset;

        float heightBlend = Mathf.Clamp01(Time.fixedDeltaTime * groundHeightSharpness);
        bodyHeightOffset = Mathf.Lerp(bodyHeightOffset, targetHeightOffset, heightBlend);
        Vector3 worldBodyOffset = characterUp * bodyHeightOffset;
        if (pelvisRoot)
        {
            Transform bodyPoseParent = pelvisRoot.parent;
            pelvisRoot.localPosition = basePelvisLocalPosition +
                                       (bodyPoseParent ? bodyPoseParent.InverseTransformVector(worldBodyOffset) : worldBodyOffset);
        }
        else
        {
            modelRoot.localPosition = baseModelRootLocalPosition +
                                      (modelRoot.parent ? modelRoot.parent.InverseTransformVector(worldBodyOffset) : worldBodyOffset);
        }

    }

    private static float GetPitchFromNormal(Vector3 groundNormal, Vector3 flatForward,
        Vector3 currentForward, Vector3 currentRight, Vector3 characterUp)
    {
        float normalUp = Vector3.Dot(groundNormal, characterUp);
        float normalForward = Vector3.Dot(groundNormal, flatForward);
        Vector3 slopeForward = (normalUp * flatForward - characterUp * normalForward).normalized;
        return Vector3.SignedAngle(currentForward, slopeForward, currentRight);
    }

}
