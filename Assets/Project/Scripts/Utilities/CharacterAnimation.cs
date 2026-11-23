using UnityEngine;

public class CharacterAnimation : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private Animator animator;
    [SerializeField] private MonoBehaviour movementIntent;
    private ICharacterMovementIntent intent;
    private CharacterMovement movement;

    private void Awake()
    {
        intent = movementIntent as ICharacterMovementIntent ?? GetComponent<ICharacterMovementIntent>();
        movement = GetComponent<CharacterMovement>();
    }

    private static readonly int MoveSpeedHash =
        Animator.StringToHash("MoveSpeed");

    private static readonly int StrafeHash =
        Animator.StringToHash("Strafe");

    private void Update()
    {
        UpdateLocomotionAnimation();
    }

    private void UpdateLocomotionAnimation()
    {
        if (animator == null || intent == null) return;
        float targetSpeed = 0f;

        bool canMove = movement == null || movement.isActiveAndEnabled;
        if (canMove && intent.MovementDirection.sqrMagnitude > 0.001f)
        {
            targetSpeed =
                intent.Sprinting
                    ? 1f
                    : 0.5f;
        }

        animator.SetFloat(
            MoveSpeedHash,
            targetSpeed,
            0.1f,
            Time.deltaTime
        );

        float strafe = intent is PlayerMovementIntent player ? player.StrafeAmount :
            Vector3.Dot(intent.MovementDirection.normalized, transform.right);
        animator.SetFloat(StrafeHash, canMove ? strafe : 0f);
    }
}
