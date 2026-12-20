using UnityEngine;

public class HorseInputReader : PlayerInputReader
{
    protected override void Awake()
    {
        base.Awake();
    }

    private void OnEnable()
    {
        inputActions.Player_Horse.Enable();
        inputActions.Player_Horse.Jump.performed += OnJump;
    }

    private void OnDisable()
    {
        MoveInput = Vector2.zero;
        ClearBufferedJump();
        inputActions.Player_Horse.Jump.performed -= OnJump;
        inputActions.Player_Horse.Disable();
    }

    private void FixedUpdate()
    {
        MoveInput = inputActions.Player_Horse.Move.ReadValue<Vector2>();
    }

}
