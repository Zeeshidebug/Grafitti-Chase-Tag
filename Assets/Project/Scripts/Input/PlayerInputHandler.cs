using UnityEngine;

[DefaultExecutionOrder(-200)]
public class PlayerInputHandler : MonoBehaviour
{
    [SerializeField] private RoundController roundController;
    public Vector2 MoveInput { get; private set; }
    public bool SprintHeld { get; private set; }
    public bool JumpPressed { get; private set; }
    public bool DebugLog { get; private set; }
    public bool DebugNext { get; private set; }
    public bool DebugPrevious { get; private set; }
    public bool Interaction { get; private set; }
    public bool InteractionHeld { get; private set; }
    public bool IsTagging { get; private set; }

    private InputSystem_Actions inputActions;
    private bool waitForInteractionRelease;
    private int ignorePressedActionsFrame = -1;

    public bool PausePressed => inputActions.Player.Pause.WasPressedThisFrame();
    public bool FreeCursorHeld => inputActions.Player.FreeCursor.IsPressed();

    internal void BindRoundController(RoundController round)
    {
        if (roundController == null) roundController = round;
    }

    internal void IgnorePausedActionsUntilReleased()
    {
        waitForInteractionRelease = inputActions.Player.Interaction.IsPressed();
        ignorePressedActionsFrame = Time.frameCount;
    }

    private void Awake()
    {
        inputActions = new InputSystem_Actions();
    }

    private void OnEnable()
    {
        inputActions.Enable();
    }

    private void OnDisable()
    {
        inputActions.Disable();
    }

    private void OnDestroy()
    {
        inputActions.Dispose();
    }

    private void Update()
    {
        var player = inputActions.Player;
        bool playing = !GameplayPauseController.IsPaused &&
            (roundController == null || roundController.CurrentState == RoundState.Playing);
        bool acceptPress = playing && Time.frameCount != ignorePressedActionsFrame;
        bool interactionHeld = player.Interaction.IsPressed();
        if (!interactionHeld) waitForInteractionRelease = false;
        bool canInteract = acceptPress && !FreeCursorHeld && !waitForInteractionRelease;
        MoveInput = playing ? player.Move.ReadValue<Vector2>() : Vector2.zero;
        SprintHeld = playing && player.Sprint.IsPressed();
        JumpPressed = acceptPress && player.Jump.WasPressedThisFrame();
        DebugLog = inputActions.Player.DebugMenu.WasPressedThisFrame();
        DebugNext = inputActions.Player.DebugNext.WasPressedThisFrame();
        DebugPrevious = inputActions.Player.DebugPrevious.WasPressedThisFrame();
        Interaction = canInteract && player.Interaction.WasPressedThisFrame();
        InteractionHeld = canInteract && interactionHeld;
        IsTagging = acceptPress && !FreeCursorHeld && player.Tagging.WasPressedThisFrame();
    }
}
