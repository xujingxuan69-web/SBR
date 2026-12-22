
public class HorseJumpState : HorseUnGroundedState
{
    public HorseJumpState(Horse _player, EntityStateMachine<Horse> _stateMachine, string _animBoolName) : base(_player, _stateMachine, _animBoolName)
    {
    }

    private const float RejumpBlendTime = .22f;
    private float blendElapsed, landingSpeed;

    public override void Enter()
    {
        base.Enter();
        landingSpeed = player.anim.GetFloat("AirSpeed");
        bool continuingAir = player.anim.GetCurrentAnimatorStateInfo(0).IsName("Base Layer.Air");
        blendElapsed = continuingAir ? 0f : RejumpBlendTime;
        player.SetJumpToVerticalSpeed();
        // Both clips in the Air blend tree are non-looping. Restart their time
        // through a blend so a second jump does not hold the last frame.
        if (continuingAir)
            player.anim.CrossFadeInFixedTime("Base Layer.Air", RejumpBlendTime, 0, 0f);
        else
            UpdateAirAnimation();
        player.kcc.ForceUnground(); //跳跃需要暂时去除KCC锁地，否则马匹会卡在地面上
    }

    protected override void UpdateAirAnimation()
    {
        blendElapsed = UnityEngine.Mathf.Min(RejumpBlendTime, blendElapsed + UnityEngine.Time.fixedDeltaTime);
        float speed = UnityEngine.Mathf.SmoothStep(landingSpeed, player.verticalSpeed, blendElapsed / RejumpBlendTime);
        player.anim.SetFloat("AirSpeed", speed);
    }
}
