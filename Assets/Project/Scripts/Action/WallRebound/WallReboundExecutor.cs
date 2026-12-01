using UnityEngine;

public class WallReboundExecutor : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private WallReboundEvaluator evaluator;
    [SerializeField] private CharacterMovement characterMovement;
    [SerializeField] private CharacterState characterState;
    [SerializeField] private StaminaSystem staminaSystem;
    [SerializeField] private ParkourDetector parkourDetector;
    [SerializeField] private Animator animator;
    [SerializeField] private StaminaHUDController staminaHUDController;

    [Header("Settings")]
    [SerializeField] private float staminaCostMultiplier = 0.1f;
    [SerializeField] private float reboundSpeedMultiplier = 1f;
    [SerializeField] private float reboundDuration = 0.25f;

    private float reboundTimer;

    public bool IsExecuting { get; private set; }
    public uint LaunchCount { get; private set; }

    public Vector3 CurrentReboundDirection
    {
        get;
        private set;
    }

    public float ReboundSpeed
    {
        get;
        private set;
    }

    private void Update()
    {
        if (!IsExecuting || GameplayPauseController.IsPaused)
            return;

        reboundTimer -= Time.deltaTime;

        if (reboundTimer <= 0f)
        {
            FinishRebound();
        }
    }

    private void OnControllerColliderHit(
        ControllerColliderHit hit)
    {
        if (IsExecuting)
            return;

        // The forward probe can already see a wall while the capsule is
        // still touching only the floor. Start the rebound on wall contact.
        var wall = parkourDetector.CurrentWallReboundSurface;
        if (wall == null || wall.ObstacleCollider != hit.collider)
            return;

        Vector3 velocity =
            characterMovement.CurrentVelocity;
        if (Vector3.Dot(new Vector3(velocity.x, 0f, velocity.z), hit.normal) >= 0f)
            return;

        WallReboundCandidate candidate =
            evaluator.Evaluate(wall, velocity, hit.normal);

        if (candidate == null ||
            !candidate.IsValid)
        {
            return;
        }

        TryExecute(candidate);
    }

    public bool TryExecute(
        WallReboundCandidate candidate)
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
            if (staminaHUDController != null)
                staminaHUDController.NotifyInsufficientStamina();
            return false;
        }


        CurrentReboundDirection =
            candidate.ReboundDirection;

        ReboundSpeed =
            candidate.ImpactSpeed;

        Vector3 reboundVelocity =
            candidate.ReboundDirection *
            candidate.ImpactSpeed *
            reboundSpeedMultiplier;

        characterMovement.ApplyReleaseMomentum(
            reboundVelocity
        );

        IsExecuting = true;
        LaunchCount++;

        reboundTimer = reboundDuration;

        characterState.SetState(
            LocomotionState.WallRebounding
        );

        animator.SetTrigger("WallRebound");

        return true;
    }

    public void FinishRebound()
    {
        IsExecuting = false;

        characterState.SetState(
            LocomotionState.Airborne
        );
    }
}
