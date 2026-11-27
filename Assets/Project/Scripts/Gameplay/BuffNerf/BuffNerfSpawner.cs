using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.AI;

public class BuffNerfSpawner : MonoBehaviour
{
    [Header("Token Prefabs")]
    [SerializeField] private List<BuffNerfToken> tokenPrefabs = new();

    [Header("Spawn Area")]
    [SerializeField] private BoxCollider spawnArea;
    [SerializeField] private LayerMask groundLayers;
    [SerializeField] private LayerMask obstacleLayers;

    [Header("Spawn Settings")]
    [SerializeField] private int tokensPerBatch = 5;
    [SerializeField] private float spawnInterval = 20f;
    [SerializeField] private float minSpawnDistance = 3f;
    [SerializeField] private int maxAttemptsPerToken = 30;
    [SerializeField] private float raycastHeight = 50f;
    [SerializeField] private float raycastDistance = 100f;
    [SerializeField] private float clearanceRadius = 0.5f;
    [SerializeField] private float groundOffset = 0.1f;

    [Header("Optional Arena Navigation Constraint")]
    [Tooltip("When assigned, random tokens require a nearby point on this agent's NavMesh and a complete path from the arena anchor.")]
    [SerializeField] private NavMeshAgent navigationAgent;
    [SerializeField] private Transform navigationAnchor;
    [SerializeField, Min(0.01f)] private float navigationTolerance = 0.5f;
    private NavMeshPath spawnPath;

    private readonly List<BuffNerfToken> spawnedTokens = new();
    private readonly List<BuffNerfToken> retiringTokens = new();

    public event System.Action<int> TokensSpawned;
    public event System.Action SpawningStopped;

    private Coroutine spawnRoutine;
    private bool isSpawning;

    public void StartSpawning()
    {
        if (isSpawning)
            return;

        RemoveTokens(retiringTokens);
        isSpawning = true;
        spawnRoutine = StartCoroutine(SpawnRoutine());
    }

    public void StopSpawning()
    {
        StopSpawnRoutine();
        DespawnCurrentBatch();
    }

    private void StopSpawnRoutine()
    {
        isSpawning = false;

        if (spawnRoutine != null)
        {
            StopCoroutine(spawnRoutine);
            spawnRoutine = null;
        }

        AudioManager.CancelWorld(this);
        SpawningStopped?.Invoke();
    }

    private IEnumerator SpawnRoutine()
    {
        while (isSpawning)
        {
            yield return new WaitForSeconds(spawnInterval);

            if (!isSpawning)
                yield break;

            DespawnCurrentBatch();
            SpawnBatch();
        }

        spawnRoutine = null;
    }

    private void SpawnBatch()
    {
        List<BuffNerfToken> availableTokens =
            GetUniqueTokenPrefabs();

        if (availableTokens.Count < tokensPerBatch)
        {
            Debug.LogWarning(
                $"BuffNerfSpawner: Need {tokensPerBatch} unique " +
                $"token types, but only found {availableTokens.Count}.",
                this
            );

            return;
        }

        Shuffle(availableTokens);

        int spawnedCount = 0;

        for (int i = 0; i < tokensPerBatch; i++)
        {
            BuffNerfToken tokenPrefab = availableTokens[i];

            if (!TryGetSpawnPosition(out Vector3 position))
            {
                Debug.LogWarning(
                    $"BuffNerfSpawner: Could not find a valid " +
                    $"position for {tokenPrefab.name}.",
                    this
                );

                continue;
            }

            BuffNerfToken token = Instantiate(
                tokenPrefab,
                position,
                tokenPrefab.transform.rotation,
                transform
            );

            token.BindSpawner(this);
            spawnedTokens.Add(token);
            spawnedCount++;
        }

        if (spawnedCount > 0)
            TokensSpawned?.Invoke(spawnedCount);

        Debug.Log(
            $"BuffNerfSpawner: Spawned {spawnedCount}/" +
            $"{tokensPerBatch} tokens."
        );
    }

    private List<BuffNerfToken> GetUniqueTokenPrefabs()
    {
        // Shuffle the full pool first so both buff and nerf variants can be
        // selected. Keep at most one token for each stat in a single wave.
        List<BuffNerfToken> candidates = new();
        HashSet<BuffNerfToken> seenPrefabs = new();
        foreach (BuffNerfToken prefab in tokenPrefabs)
            if (prefab != null && prefab.EffectData != null && seenPrefabs.Add(prefab))
                candidates.Add(prefab);
        Shuffle(candidates);

        List<BuffNerfToken> uniqueTokens = new();
        HashSet<StatType> usedTypes = new();

        foreach (BuffNerfToken prefab in candidates)
        {
            if (usedTypes.Add(prefab.StatType))
            {
                uniqueTokens.Add(prefab);
            }
        }

        return uniqueTokens;
    }

    private bool TryGetSpawnPosition(out Vector3 position)
    {
        position = Vector3.zero;

        if (spawnArea == null)
            return false;

        Bounds bounds = spawnArea.bounds;

        for (int attempt = 0;
             attempt < maxAttemptsPerToken;
             attempt++)
        {
            float x = Random.Range(
                bounds.min.x,
                bounds.max.x
            );

            float z = Random.Range(
                bounds.min.z,
                bounds.max.z
            );

            Vector3 rayOrigin = new Vector3(
                x,
                bounds.max.y + raycastHeight,
                z
            );

            if (!Physics.Raycast(
                    rayOrigin,
                    Vector3.down,
                    out RaycastHit hit,
                    raycastDistance,
                    groundLayers,
                    QueryTriggerInteraction.Ignore))
            {
                continue;
            }

            Vector3 candidatePosition =
                hit.point + Vector3.up * groundOffset;

            if (!IsNavigableGround(hit.point))
                continue;

            if (IsTooCloseToOtherTokens(candidatePosition))
                continue;

            if (IsPositionBlocked(candidatePosition))
                continue;

            position = candidatePosition;
            return true;
        }

        return false;
    }

    private bool IsNavigableGround(Vector3 groundPoint)
    {
        // Existing scenes retain their authored physics-only placement.
        if (navigationAgent == null) return true;
        if (navigationAnchor == null) return false;
        var filter = new NavMeshQueryFilter
        {
            agentTypeID = navigationAgent.agentTypeID,
            areaMask = navigationAgent.areaMask
        };
        if (!NavMesh.SamplePosition(groundPoint, out var target, navigationTolerance, filter) ||
            !NavMesh.SamplePosition(navigationAnchor.position, out var start, 1f, filter))
            return false;
        spawnPath ??= new NavMeshPath();
        return NavMesh.CalculatePath(start.position, target.position, filter, spawnPath) &&
            spawnPath.status == NavMeshPathStatus.PathComplete;
    }

    private bool IsTooCloseToOtherTokens(Vector3 position)
    {
        foreach (BuffNerfToken token in spawnedTokens)
        {
            if (token == null)
                continue;

            float distance = Vector3.Distance(
                position,
                token.transform.position
            );

            if (distance < minSpawnDistance)
                return true;
        }

        return false;
    }

    private bool IsPositionBlocked(Vector3 position)
    {
        if (obstacleLayers.value == 0)
            return false;

        Vector3 checkPosition =
            position + Vector3.up * clearanceRadius;

        return Physics.CheckSphere(
            checkPosition,
            clearanceRadius,
            obstacleLayers,
            QueryTriggerInteraction.Ignore
        );
    }

    private void DespawnCurrentBatch()
    {
        retiringTokens.RemoveAll(token => token == null);
        foreach (BuffNerfToken token in spawnedTokens)
        {
            if (token == null) continue;
            token.BeginDespawn();
            retiringTokens.Add(token);
        }
        spawnedTokens.Clear();
    }

    private static void RemoveTokens(List<BuffNerfToken> tokens)
    {
        foreach (BuffNerfToken token in tokens)
        {
            if (token != null)
                token.RemoveImmediately();
        }
        tokens.Clear();
    }

    private void Shuffle<T>(List<T> list)
    {
        for (int i = list.Count - 1; i > 0; i--)
        {
            int randomIndex = Random.Range(0, i + 1);

            (list[i], list[randomIndex]) =
                (list[randomIndex], list[i]);
        }
    }

    private void OnDisable()
    {
        StopSpawnRoutine();
        RemoveTokens(spawnedTokens);
        RemoveTokens(retiringTokens);
    }

    private void OnDrawGizmosSelected()
    {
        if (spawnArea == null)
            return;

        Gizmos.color = Color.cyan;
        Gizmos.DrawWireCube(
            spawnArea.bounds.center,
            spawnArea.bounds.size
        );
    }
}
