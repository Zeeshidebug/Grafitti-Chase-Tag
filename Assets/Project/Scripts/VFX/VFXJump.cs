using UnityEngine;

public class JumpVFXController : MonoBehaviour
{
    [Header("VFX Prefabs")]
    [SerializeField] private GameObject jumpStartVFX;
    [SerializeField] private GameObject jumpLandVFX;

    [Header("VFX Position Settings")]
    [SerializeField] private Transform jumpStartPoint;
    [SerializeField] private Transform jumpLandPoint;
    [Tooltip("Vertical offset from character origin when no emission point is assigned.")]
    [SerializeField] private float groundOffset = -0.9f;
    [SerializeField] private float destroyDelay = 2.0f;

    private CharacterMovement movement;

    private void Awake() => movement = GetComponent<CharacterMovement>();

    private void OnEnable()
    {
        if (movement == null) return;
        movement.Jumped += OnJump;
        movement.Landed += OnLand;
    }

    private void OnDisable()
    {
        if (movement == null) return;
        movement.Jumped -= OnJump;
        movement.Landed -= OnLand;
    }

    private void OnJump() => SpawnVFX(jumpStartVFX, jumpStartPoint);
    private void OnLand() => SpawnVFX(jumpLandVFX, jumpLandPoint);


    private void SpawnVFX(GameObject vfxPrefab, Transform point)
    {
        if (vfxPrefab == null) return;
        Vector3 spawnPosition = point != null ? point.position : transform.position + Vector3.up * groundOffset;
        
        GameObject spawnedInstance = Instantiate(vfxPrefab, spawnPosition, point != null ? point.rotation : Quaternion.identity);

        Destroy(spawnedInstance, destroyDelay);
    }
}
