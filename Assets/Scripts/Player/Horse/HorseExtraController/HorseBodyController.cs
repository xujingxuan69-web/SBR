using UnityEngine;
using KinematicCharacterController;

[DefaultExecutionOrder(9000)]
public class HorseBodyController : MonoBehaviour
{
    [SerializeField] private Horse player;
    [SerializeField] private Transform modelRoot;
    [SerializeField] private HorseGroundFootIK groundFootIK;
    [SerializeField, Min(0f)] private float groundRotationRatio = 5f;
    [SerializeField, Min(0f)] private float maxRotationAngle = 45f;
    [SerializeField, Min(0f)] private float groundHeightSharpness = 6f;
    [SerializeField, Min(0f)] private float maxGroundHeightOffset = 0.25f;

    private KinematicCharacterMotor motor;
    private Vector3 baseModelRootLocalPosition;
    private Vector3 lastGroundNormal = Vector3.up;
    private bool hasGroundNormal;
    private float pitchAngle;
    private float bodyHeightOffset;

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
        float blend = 1f - Mathf.Exp(-groundRotationRatio * Time.fixedDeltaTime);

        var grounding = motor.GroundingStatus;
        if (grounding.FoundAnyGround && grounding.GroundNormal.sqrMagnitude > 0.0001f)
        {
            lastGroundNormal = grounding.GroundNormal.normalized;
            hasGroundNormal = true;
        }

        Vector3 supportPoint = Vector3.zero;
        Vector3 slopeForward = Vector3.zero;
        bool hasFootFrame = !player.IsMoving && groundFootIK &&
                            groundFootIK.TryGetBodyGroundFrame(out supportPoint, out slopeForward);
        bool hasGroundContext = grounding.FoundAnyGround || player.HasGroundingGrace || player.IsBlockedBySteepSlope;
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

        pitchAngle = Mathf.Max(Mathf.LerpAngle(pitchAngle, targetPitchAngle, blend), -maxRotationAngle);
        currentRotation = Quaternion.AngleAxis(pitchAngle, currentRight) * currentRotation;
        modelRoot.localRotation = Quaternion.Inverse(player.transform.rotation) * currentRotation;

        float targetHeightOffset = bodyHeightOffset;
        bool heightAdjustmentAllowed = hasGroundContext && !player.IsMoving &&
                                       player.stateMachine != null &&
                                       player.stateMachine.currentState != player.jumpState &&
                                       player.stateMachine.currentState != player.airState;
        if (!heightAdjustmentAllowed)
            targetHeightOffset = 0f;
        else if (groundFootIK && groundFootIK.TryGetReachBasedBodyHeightOffset(
                     bodyHeightOffset, maxGroundHeightOffset, out float reachableHeightOffset))
            targetHeightOffset = reachableHeightOffset;

        float heightBlend = 1f - Mathf.Exp(-groundHeightSharpness * Time.fixedDeltaTime);
        bodyHeightOffset = Mathf.Lerp(bodyHeightOffset, targetHeightOffset, heightBlend);
        Vector3 worldBodyOffset = characterUp * bodyHeightOffset;
        modelRoot.localPosition = baseModelRootLocalPosition +
                                  (modelRoot.parent ? modelRoot.parent.InverseTransformVector(worldBodyOffset) : worldBodyOffset);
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
