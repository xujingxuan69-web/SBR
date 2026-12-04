using UnityEngine;

public class HorseGroundedState : HorseState
{
    float smoothedAnimRate;
    float targetAnimRate;

    public HorseGroundedState(Horse _player, EntityStateMachine<Horse> _stateMachine, string _animBoolName)
        : base(_player, _stateMachine, _animBoolName)
    {
    }

    public override void Enter()
    {
        base.Enter();
        player.InputReader.SetGroundedTime();
    }

    public override void Exit()
    {
        base.Exit();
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
        targetAnimRate = 0.1f * Mathf.Abs(horizontalInput);
        smoothedAnimRate = Mathf.Lerp(smoothedAnimRate, targetAnimRate, Time.fixedDeltaTime);

        float Speed = player.horizontalSpeed;
        float animRate = Mathf.Sign(Speed) * Mathf.Clamp01(Mathf.Abs(Speed) / 
            player.GetAttributeValue(player.attributeSystem.SpeedForwardMaxLimit) + smoothedAnimRate);

        player.anim.SetFloat("GroundSpeed", animRate);
    }
}
