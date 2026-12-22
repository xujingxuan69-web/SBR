using UnityEngine;

public class HorseGroundedState : HorseState
{
    private const float LaunchBlendTime = .22f;
    private float launchTime = LaunchBlendTime;
    private const float ForwardStartSpeed = 0.3f;
    private static readonly int GroundSpeed = Animator.StringToHash("GroundSpeed");
    private static readonly int GroundPlayback = Animator.StringToHash("GroundPlayback");

    public HorseGroundedState(Horse _player, EntityStateMachine<Horse> _stateMachine, string _animBoolName)
        : base(_player, _stateMachine, _animBoolName)
    {
    }

    public override void Enter()
    {
        base.Enter();
        launchTime = LaunchBlendTime;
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

        float previousSpeed = player.horizontalSpeed;
        player.ChangeHorizontalSpeedBy(acc);

        // Only launch from rest. Keep the continuous braking curve when reversing direction.
        if (verticalInput > 0.1f && previousSpeed == 0f && player.horizontalSpeed > 0f &&
            player.IsStableGrounded && !player.IsBlockedBySteepSlope)
        {
            float startSpeed = Mathf.Min(ForwardStartSpeed, player.EffectiveForwardCap);
            if (player.horizontalSpeed < startSpeed)
                player.SetHorizontalSpeedAs(startSpeed);
        }
        
    }

    private void UpdateGroundAnim()
    {
        player.EnsureSpeedReferences();
        float speed = Mathf.Max(0f, player.horizontalSpeed);
        float run = player.InitialRunSpeed;
        // Ease the first Idle -> Walk samples without delaying the motor or changing cadence.
        if (speed <= 0f) launchTime = 0f;
        else if (launchTime < LaunchBlendTime)
        {
            launchTime = Mathf.Min(LaunchBlendTime, launchTime + Time.fixedDeltaTime);
            speed *= Mathf.SmoothStep(0f, 1f, launchTime / LaunchBlendTime);
        }
        player.anim.SetFloat(GroundSpeed, speed);
        player.anim.SetFloat(GroundPlayback, run > 0f ? Mathf.Max(1f, speed / run) : 1f);
    }
}
