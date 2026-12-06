using UnityEngine;

[RequireComponent(typeof(CharacterController))]
[RequireComponent(typeof(CharacterState))]
public class CharacterMovement : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Animator animator;
    [SerializeField] private StaminaHUDController staminaHUDController;
    [Header("Movement")]
    [SerializeField] private float moveSpeed = 5f;
    [SerializeField] private float sprintSpeed = 8f;
    [SerializeField] private float speedChangeRate = 8f;
    [SerializeField] private float rotationSpeed = 5f;
    [SerializeField] private float sprintStaminaCostRate = 0.05f;
    [SerializeField] private float jumpStaminaCostRate = 0.25f;

    [Header("Gravity")]
    [SerializeField] private float gravity = -9.81f;

    [Header("Jump")]
    [SerializeField] private float jumpHeight = 2f;
    [Tooltip("A passive fall must drop farther than this distance to play airborne and landing effects. Jumps and parkour launches keep their own timing.")]
    [SerializeField, Min(0f)] private float minimumFallHeight = 0.5f;
    [SerializeField] private float highFallThreshold = 3f;
    private float fallPeakY;
    private bool awaitingSpawnContact = true;
    private bool traversalLandingPending;
    private bool trackingFall;

    [Header("Release Momentum")]
    [SerializeField] private float releaseMomentumDecay = 5f;

    private CharacterController characterController;
    private ICharacterMovementIntent movementIntent;
    private CharacterState characterState;
    private StaminaSystem staminaSystem;
    private SlideExecutor slideExecutor;
    private PoleSpinExecutor poleSpinExecutor;
    private WallReboundExecutor wallReboundExecutor;
    private TicTacExecutor ticTacExecutor;
    private BuffNerfController buffNerfController;

    private float currentSpeed;
    private float verticalVelocity;

    public float CurrentSpeed => currentSpeed;
    public Animator CharacterAnimator => animator;
    public event System.Action Jumped;
    public event System.Action Landed;
    public float SprintSpeed => sprintSpeed;
    public float JumpHeight => jumpHeight;
    public float Gravity => gravity;
    public Vector3 CurrentVelocity { get; private set; }
    public float VerticalVelocity => verticalVelocity;
    public bool HasGroundSupport => !awaitingSpawnContact && characterController.isGrounded &&
        characterState.CurrentState == LocomotionState.Grounded && !jumpAnimationActive;
    private Vector3 releaseMomentum;
    private bool jumpAnimationActive;


    private void Awake()
    {
        characterController = GetComponent<CharacterController>();
        movementIntent = GetComponent<ICharacterMovementIntent>();
        currentSpeed = moveSpeed;
        characterState = GetComponent<CharacterState>();
        characterState.Changed += OnLocomotionChanged;
        staminaSystem = GetComponent<StaminaSystem>();
        slideExecutor = GetComponent<SlideExecutor>();
        poleSpinExecutor = GetComponent<PoleSpinExecutor>();
        wallReboundExecutor = GetComponent<WallReboundExecutor>();
        ticTacExecutor = GetComponent<TicTacExecutor>();
        buffNerfController = GetComponent<BuffNerfController>();

        if (movementIntent == null)
        {
            Debug.LogError(
                "CharacterMovement requires a component " +
                "implementing ICharacterMovementIntent.",
                this
            );

            enabled = false;
            return;
        }
    }

    private void OnDestroy()
    {
        if (characterState != null) characterState.Changed -= OnLocomotionChanged;
    }

    private void OnDisable() => AudioManager.CancelWorld(this);

    public void SpawnAt(Transform marker)
    {
        ResetRoundState();

        Vector3 previousPosition = transform.position;
        characterController.enabled = false;
        transform.rotation = marker.rotation;
        // Markers can sit slightly above the floor. Land the standing capsule
        // and the navigation proxy on the same surface.
        Vector3 feet = marker.position;
        float probeLift = characterController.skinWidth + 0.1f;
        int groundMask = Physics.DefaultRaycastLayers & ~(1 << gameObject.layer);
        if (Physics.Raycast(feet + Vector3.up * probeLift, Vector3.down, out RaycastHit ground,
            characterController.height + probeLift, groundMask, QueryTriggerInteraction.Ignore))
            feet = ground.point;

        transform.position = feet - CharacterControllerGeometry.GetWorldBottomOffset(characterController);
        GetComponent<AINavMeshDriver>()?.ResetForSpawn(feet);
        GetComponent<PlayerMovementIntent>()?.OnSpawn(transform.position - previousPosition);
        characterController.enabled = true;
        ClearTrailHistory();
    }

    // Called while the round cover is closed. Cancel actions before resetting
    // animation so their exit triggers cannot leak into the next round.
    public void ResetForRound()
    {
        ResetRoundState();
        ClearTrailHistory();
    }

    private void ResetRoundState()
    {
        GetComponent<VaultExecutor>()?.CancelForSpawn();
        GetComponent<ClimbExecutor>()?.CancelForSpawn();
        slideExecutor?.CancelForSpawn();
        if (poleSpinExecutor != null && poleSpinExecutor.IsExecuting)
            poleSpinExecutor.FinishSpin();
        if (wallReboundExecutor != null && wallReboundExecutor.IsExecuting)
            wallReboundExecutor.FinishRebound();
        if (ticTacExecutor != null && ticTacExecutor.IsExecuting)
            ticTacExecutor.FinishTicTac();

        characterState.SetState(LocomotionState.Grounded);
        AudioManager.CancelWorld(this);
        currentSpeed = moveSpeed;
        verticalVelocity = 0f;
        CurrentVelocity = Vector3.zero;
        releaseMomentum = Vector3.zero;
        trackingFall = false;
        jumpAnimationActive = false;
        awaitingSpawnContact = true;
        traversalLandingPending = false;

        buffNerfController?.ResetForRound();
        staminaSystem?.ResetForRound();
        staminaHUDController?.ResetForRound();
        GetComponent<TaggingController>()?.ResetForRound();
        GetComponent<TagReceiver>()?.ResetForRound();
        GetComponent<AIActionController>()?.ResetForSpawn();
        GetComponent<UtilityAIController>()?.ResetForSpawn();
        GetComponent<PlayerMovementIntent>()?.OnSpawn(Vector3.zero);
        var aiIntent = GetComponent<AIMovementIntent>();
        if (aiIntent != null)
        {
            aiIntent.SetMovementIntent(Vector3.zero, transform.forward);
            aiIntent.SetJumpPressed(false);
        }


        if (animator != null && animator.runtimeAnimatorController != null)
        {
            // Re-enter the controller's authored default states on every layer,
            // including when the gameplay gate has disabled the Animator.
            animator.Rebind();
            animator.Update(0f);
        }

        // Clear world-space history without stopping continuously simulated
        // sprint/buff systems, whose controllers toggle emission each frame.
        foreach (var particles in GetComponentsInChildren<ParticleSystem>(true))
            particles.Clear(true);
    }

    private void ClearTrailHistory()
    {
        // Unity can sample a moved Transform even while emission is disabled.
        // Clear after the capsule reaches its final position for this round.
        foreach (var trail in GetComponentsInChildren<TrailRenderer>(true))
        {
            trail.emitting = false;
            trail.Clear();
        }
    }

    private void Update()
    {
        if (GameplayPauseController.IsPaused)
            return;

        if (characterState.CurrentState == LocomotionState.Vaulting ||
            characterState.CurrentState == LocomotionState.Climbing)
        {
            return;
        }

        float previousY = transform.position.y;
        HandleMovement();
        UpdateGroundContact(previousY);
        HandleRotation();
        HandleGravity();
        HandleStaminaRegeneration();
        HandleSprintStamina();
    }

    private void HandleMovement()
    {
        Vector3 direction;

        if (slideExecutor.IsExecuting)
        {
            direction = slideExecutor.CurrentSlideDirection;
        }
        else if (poleSpinExecutor.IsExecuting)
        {
            direction =
                poleSpinExecutor.CurrentSpinDirection;
        }
        else if (wallReboundExecutor.IsExecuting)
        {
            direction =
                wallReboundExecutor.CurrentReboundDirection;

            currentSpeed =
                wallReboundExecutor.ReboundSpeed;
        }
        else if (ticTacExecutor.IsExecuting)
        {
            direction =
                ticTacExecutor.CurrentTicTacDirection;

            currentSpeed =
                ticTacExecutor.LaunchSpeed;
        }
        else
        {
            direction = movementIntent.MovementDirection;
        }

        float targetSpeed = CalculateFinalSpeed();

        currentSpeed = Mathf.MoveTowards(
            currentSpeed,
            targetSpeed,
            speedChangeRate * Time.deltaTime
        );

        Vector3 velocity =
            direction * currentSpeed;

        velocity += releaseMomentum;

        velocity.y = verticalVelocity;

        CurrentVelocity = velocity;

        releaseMomentum =
    Vector3.MoveTowards(
        releaseMomentum,
        Vector3.zero,
        releaseMomentumDecay * Time.deltaTime
    );

        characterController.Move(
            velocity * Time.deltaTime
        );
    }

    private void HandleRotation()
    {
        Vector3 direction;

        if (poleSpinExecutor.IsExecuting)
        {
            direction =
                poleSpinExecutor.CurrentSpinDirection;
        }
        else if (wallReboundExecutor.IsExecuting)
        {
            direction =
                wallReboundExecutor.CurrentReboundDirection;
        }
        else if (ticTacExecutor.IsExecuting)
        {
            direction =
                ticTacExecutor.CurrentTicTacDirection;
        }
        else
        {
            direction =
                movementIntent.FacingDirection;
        }
        if (direction.sqrMagnitude < 0.001f)
        {
            return;
        }

        Quaternion targetRotation =
            Quaternion.LookRotation(direction);

        transform.rotation = Quaternion.Slerp(
            transform.rotation,
            targetRotation,
            rotationSpeed * Time.deltaTime
        );
    }

    private void HandleGravity()
    {
        if (characterController.isGrounded &&
            verticalVelocity < 0f)
        {
            verticalVelocity = -2f;
        }

        if (movementIntent.JumpPressed &&
            characterState.CurrentState == LocomotionState.Grounded)
        {
            if (!TryJump())
                return;
        }

        verticalVelocity += gravity * Time.deltaTime;
    }

    private static bool OwnsTraversalPose(LocomotionState state)
    {
        return state == LocomotionState.Vaulting || state == LocomotionState.Climbing ||
               state == LocomotionState.Sliding || state == LocomotionState.PoleSpinning ||
               state == LocomotionState.WallRebounding;
    }

    private void OnLocomotionChanged(LocomotionState previous, LocomotionState next)
    {
        UpdateTraversalAudio(previous, next);
        bool ownsPose = OwnsTraversalPose(next);
        if (animator != null)
            animator.SetBool("TraversalActive", ownsPose);

        if (ownsPose || next == LocomotionState.TicTacing)
        {
            if (ownsPose && ticTacExecutor != null && ticTacExecutor.IsExecuting)
                ticTacExecutor.FinishTicTac();
            if (animator != null)
            {
                animator.SetBool("Airborne", false);
                animator.ResetTrigger("JumpIn");
                animator.ResetTrigger("JumpOut");
                animator.ResetTrigger("HighJumpOut");
            }
            jumpAnimationActive = next == LocomotionState.TicTacing || next == LocomotionState.WallRebounding;
            traversalLandingPending = false;
            awaitingSpawnContact = false;
            if (next != LocomotionState.WallRebounding) trackingFall = false;
        }
        if (previous == LocomotionState.Climbing || previous == LocomotionState.Vaulting)
        {
            // The executor moved the capsule along its own path. Retire the
            // approach jump and let the next downward Move confirm support.
            verticalVelocity = -2f;
            traversalLandingPending = true;
        }
        if (next == LocomotionState.Airborne &&
            (previous == LocomotionState.PoleSpinning || previous == LocomotionState.WallRebounding))
            jumpAnimationActive = true;
    }

    private void UpdateTraversalAudio(LocomotionState previous, LocomotionState next)
    {
        if (previous == LocomotionState.Grounded)
            AudioManager.Cancel(AudioManager.Cue.Footstep, this);

        if (previous == LocomotionState.Sliding)
            AudioManager.Cancel(AudioManager.Cue.Slide, this, stopPlaying: true);
        else if (previous == LocomotionState.PoleSpinning)
            AudioManager.Cancel(AudioManager.Cue.PoleSpin, this, stopPlaying: true);
        else if (previous == LocomotionState.Vaulting || previous == LocomotionState.Climbing)
            AudioManager.Cancel(AudioManager.Cue.VaultClimb, this);

        AudioManager.Cue? cue = next switch
        {
            LocomotionState.Vaulting or LocomotionState.Climbing => AudioManager.Cue.VaultClimb,
            LocomotionState.TicTacing or LocomotionState.WallRebounding => AudioManager.Cue.Jump,
            LocomotionState.Sliding => AudioManager.Cue.Slide,
            LocomotionState.PoleSpinning => AudioManager.Cue.PoleSpin,
            _ => null
        };
        if (cue.HasValue)
            AudioManager.PlayWorld(cue.Value, this);
    }

    private void UpdateGroundContact(float previousY)
    {
        var state = characterState.CurrentState;
        bool rebound = state == LocomotionState.WallRebounding;
        if (OwnsTraversalPose(state) && !rebound) return;

        bool grounded = characterController.isGrounded;
        float y = transform.position.y;
        if (!grounded)
        {
            fallPeakY = trackingFall ? Mathf.Max(fallPeakY, y) : Mathf.Max(previousY, y);
            trackingFall = true;
        }

        // Include the displacement of the Move that makes ground contact.
        // A short final step can be what takes the drop past the threshold.
        float dropHeight = trackingFall ? fallPeakY - y : 0f;
        if (dropHeight > characterController.skinWidth) awaitingSpawnContact = false;
        if (dropHeight > minimumFallHeight) jumpAnimationActive = true;

        if (!grounded)
        {
            if (!rebound)
            {
                characterState.SetState(LocomotionState.Airborne);
                if (animator != null)
                    animator.SetBool("Airborne", !awaitingSpawnContact && (jumpAnimationActive || traversalLandingPending));
            }
            return;
        }

        // A launch accepted during Move has not yet taken its first upward step.
        if (verticalVelocity > 0f && !trackingFall &&
            (jumpAnimationActive || state == LocomotionState.TicTacing)) return;

        bool landed = traversalLandingPending || (trackingFall && jumpAnimationActive && !awaitingSpawnContact);
        if (ticTacExecutor.IsExecuting) ticTacExecutor.FinishTicTac();
        if (!rebound) characterState.SetState(LocomotionState.Grounded);
        if (animator != null) animator.SetBool("Airborne", false);
        if (landed)
        {
            bool highFall = trackingFall && dropHeight >= highFallThreshold;
            AudioManager.PlayWorld(highFall ? AudioManager.Cue.HighLanding : AudioManager.Cue.Landing, this);
            if (animator != null)
            {
                animator.ResetTrigger("JumpIn");
                animator.SetTrigger(highFall ? "HighJumpOut" : "JumpOut");
            }
            Landed?.Invoke();
        }
        trackingFall = false;
        traversalLandingPending = false;
        jumpAnimationActive = false;
        if (CurrentVelocity.y < 0f) awaitingSpawnContact = false;
    }

    private float CalculateFinalSpeed()
    {
        float baseSpeed;

        if (staminaSystem.IsExhausted)
            baseSpeed = moveSpeed * 0.6f;
        else if (movementIntent.Sprinting)
            baseSpeed = sprintSpeed;
        else
            baseSpeed = moveSpeed;

        float movementSpeedMultiplier =
            buffNerfController.GetStatMultiplier(
                StatType.MovementSpeed
            );

        baseSpeed *= movementSpeedMultiplier;

        if (slideExecutor.IsExecuting)
            return baseSpeed * slideExecutor.SlideSpeedMultiplier;

        return baseSpeed;
    }

    private void HandleStaminaRegeneration()
    {
        if (movementIntent.Sprinting)
            return;

        if (characterState.CurrentState != LocomotionState.Grounded)
            return;

        staminaSystem.Regenerate(Time.deltaTime);
    }

    private void HandleSprintStamina()
    {
        if (!movementIntent.Sprinting)
            return;

        if (staminaSystem.IsExhausted)
            return;

        if (characterState.CurrentState != LocomotionState.Grounded)
            return;

        float staminaCost =
            staminaSystem.MaxStamina
            * sprintStaminaCostRate
            * Time.deltaTime;

        staminaSystem.ConsumeContinuous(staminaCost);
    }

    // Additional methods
    public bool TryJump()
    {
        if (characterState.CurrentState != LocomotionState.Grounded ||
            staminaSystem == null)
        {
            return false;
        }

        float staminaCost =
            staminaSystem.MaxStamina * jumpStaminaCostRate;

        if (!staminaSystem.TryConsume(staminaCost))
        {
            if (staminaHUDController != null)
                staminaHUDController.NotifyInsufficientStamina();
            return false;
        }

        verticalVelocity = Mathf.Sqrt(jumpHeight * -2f * gravity);
        jumpAnimationActive = true;
        awaitingSpawnContact = false;

        if (animator != null)
        {
            animator.ResetTrigger("JumpOut");
            animator.ResetTrigger("HighJumpOut");
            animator.SetTrigger("JumpIn");
        }

        Jumped?.Invoke();
        AudioManager.PlayWorld(AudioManager.Cue.Jump, this);
        return true;
    }

    public void ApplyReleaseMomentum(Vector3 momentum)
    {
        releaseMomentum =
            new Vector3(
                momentum.x,
                0f,
                momentum.z
            );

        verticalVelocity =
            momentum.y;
    }

    public void SetVerticalVelocity(float velocity)
    {
        verticalVelocity = velocity;
    }
}
