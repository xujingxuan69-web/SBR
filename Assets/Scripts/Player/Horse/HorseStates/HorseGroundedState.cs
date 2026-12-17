using UnityEngine;

public class HorseGroundedState : HorseState
{
    // Horse_AC/Ground uses 0.15 for WalkForward and 1 for Run.
    private const float FullRunSpeed = 20f;
    private const float FullWalkSpeed = 0.15f * FullRunSpeed;
    private static readonly int GroundSpeed = Animator.StringToHash("GroundSpeed");
    internal static readonly int GroundPlayback = Animator.StringToHash("GroundPlayback");
    private readonly float meanSquaredTurnRadius;

    public HorseGroundedState(Horse _player, EntityStateMachine<Horse> _stateMachine, string _animBoolName)
        : base(_player, _stateMachine, _animBoolName)
    {
        var locomotion = _player.GetComponent<HorseLocomotionFootController>();
        var contacts = locomotion ? locomotion.ContactData : null;
        if (!contacts || contacts.walkSupport == null || contacts.walkSupport.Length != 4) return;

        // Baked stance positions are relative to the horse's rotation pivot.
        foreach (var support in contacts.walkSupport)
        {
            Vector3 p = _player.transform.TransformVector(support.position);
            meanSquaredTurnRadius += Vector3.Cross(_player.transform.up, p).sqrMagnitude * 0.25f;
        }
    }

    public override void Enter()
    {
        base.Enter();
        player.InputReader.SetGroundedTime();
    }

    public override void FixedUpdate()
    {
        base.FixedUpdate();
        HandleMovement();
        UpdateGroundAnim();
        player.SetTurnInput(horizontalInput);

        if (player.IsStableGrounded)
        {
            player.ResetVerticalSpeed();
            player.InputReader.SetGroundedTime();
        }
        else if (!player.IsUnstableGrounded && !player.IsBlockedBySteepSlope && !player.HasGroundingGrace)
        {
            stateMachine.ChangeState(player.airState);
            return;
        }

        if (player.InputReader.CheckJumpPressed()) //必须呈包含关系，否则跳跃会被提前消耗掉
        {
            stateMachine.ChangeState(player.jumpState);
            return;
        }

    }

    private void HandleMovement()
    {
        float acc = 0f;

        if (verticalInput > 0.1f) acc = 
                player.GetAttributeValue(player.attributeSystem.AccelerationForward);
        else if (verticalInput < -0.1f) acc = 
                -player.GetAttributeValue(player.attributeSystem.AccelerationBackward);
        else
        {   //无输入，自动降速
            if (player.IsMoving)
            {
                acc = -Mathf.Sign(player.horizontalSpeed) * 
                    player.GetAttributeValue(player.attributeSystem.Deceleration);
            }
            else
            {
                player.SetHorizontalSpeedAs(0f);
            }
        }

        bool isOpposite = Mathf.Sign(verticalInput) != Mathf.Sign(player.horizontalSpeed) && player.IsMoving; //相反按键急停
        if (isOpposite) acc += Mathf.Sign(acc) *
                player.GetAttributeValue(player.attributeSystem.Deceleration);

        player.ChangeHorizontalSpeedBy(acc);
        
    }

    private void UpdateGroundAnim()
    {
        float speed = player.horizontalSpeed;
        if (speed > 0f && speed < FullWalkSpeed && player.TurnYawRate != 0f && meanSquaredTurnRadius > 0f)
        {
            float yaw = player.TurnYawRate * Mathf.Deg2Rad;
            float combined = Mathf.Sqrt(speed * speed + yaw * yaw * meanSquaredTurnRadius);
            speed = Mathf.Lerp(speed, Mathf.Min(combined, FullWalkSpeed),
                HorseLocomotionFootController.TravelBlend(speed));
        }

        // Preserve the existing reverse mapping.
        float signedTravel = speed < 0f
            ? -Mathf.Clamp01(-speed / Mathf.Max(0.001f, player.GetAttributeValue(player.attributeSystem.SpeedForwardMaxLimit)))
            : Mathf.Clamp01(speed / FullRunSpeed);
        player.anim.SetFloat(GroundSpeed, signedTravel);
        player.anim.SetFloat(GroundPlayback, 1f);
    }
}
