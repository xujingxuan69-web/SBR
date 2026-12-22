
public class HorseUnGroundedState : HorseState
{
    public HorseUnGroundedState(Horse _player, EntityStateMachine<Horse> _stateMachine, string _animBoolName) : base(_player, _stateMachine, _animBoolName)
    {
    }

    public override void Enter()
    {
        base.Enter();
    }

    public override void Exit()
    {
        base.Exit();
    }

    protected virtual void UpdateAirAnimation()
    {
        player.anim.SetFloat("AirSpeed", player.verticalSpeed);
    }

    public override void FixedUpdate()
    {
        base.FixedUpdate();
        player.SetTurnInput(horizontalInput * 0.3f);    //控制空中旋转速度

        if (player.IsStableGrounded || player.IsUnstableGrounded || player.IsBlockedBySteepSlope)
        {
            // A buffered takeoff is one continuous Air pose. Avoid enabling ground IK
            // and starting an Air -> Ground transition for a single physics tick.
            if (player.IsStableGrounded)
            {
                player.InputReader.SetGroundedTime();
                if (player.InputReader.CheckJumpPressed())
                {
                    stateMachine.ChangeState(player.jumpState);
                    return;
                }
            }
            stateMachine.ChangeState(player.groundedState);
            return;
        }

        UpdateAirAnimation();

        player.IsObstacleInFront(); //后续要更改逻辑，因为撞墙的头部逻辑不同
    }
}
