using UnityEngine;

public class TicTacExecutor : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private CharacterMovement characterMovement;
    [SerializeField] private CharacterState characterState;
    [SerializeField] private StaminaSystem staminaSystem;
    [SerializeField] private Animator animator;
    [SerializeField] private StaminaHUDController staminaHUDController;

    [Header("Settings")]
    [SerializeField] private float staminaCostMultiplier = 0.25f;
    [SerializeField] private float verticalLaunchVelocity = 7f;

    public bool IsExecuting { get; private set; }
    public uint LaunchCount { get; private set; }


    public Vector3 CurrentTicTacDirection
    {
        get;
        private set;
    }

    public float LaunchSpeed
    {
        get;
        private set;
    }



    public bool TryExecute(
        TicTacCandidate candidate)
    {
        if (IsExecuting)
            return false;

        if (candidate == null ||
            !candidate.IsValid)
        {
            return false;
        }

        float staminaCost =
            staminaSystem.MaxStamina *
            staminaCostMultiplier;

        if (!staminaSystem.TryConsume(staminaCost))
        {
            if (staminaHUDController != null) staminaHUDController.NotifyInsufficientStamina();
            return false;
        }


        CurrentTicTacDirection =
            candidate.TicTacDirection;

        LaunchSpeed =
            candidate.LaunchSpeed;

        characterMovement.SetVerticalVelocity(
            verticalLaunchVelocity
        );

        IsExecuting = true;
        LaunchCount++;


        characterState.SetState(
            LocomotionState.TicTacing
        );

        if (animator != null)
        {
            bool wallOnRight = Vector3.Dot(transform.right, candidate.WallNormal) < 0f;
            animator.SetTrigger(wallOnRight ? "TicTacRight" : "TicTac");
        }

        return true;
    }

    public void FinishTicTac()
    {
        IsExecuting = false;
    }
}
