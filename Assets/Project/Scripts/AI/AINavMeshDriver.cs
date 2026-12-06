
using UnityEngine;
using UnityEngine.AI;

[RequireComponent(typeof(NavMeshAgent))]
public partial class AINavMeshDriver : MonoBehaviour
{
    private const float SurfaceExitStallSeconds = 0.6f;
    private const float SurfaceExitProgressDistance = 0.12f;
    private const float SurfaceExitRetrySeconds = 1f;
    private const float SurfaceExitMaxDrop = 5f;
    private static readonly float[] SurfaceExitSearchAngles =
        { 45f, -45f, 90f, -90f, 135f, -135f, 180f, 0f };

    [Header("References")]
    [SerializeField] private AIMovementIntent movementIntent;
    [SerializeField] private ParkourDetector parkourDetector;
    [SerializeField] private CharacterState characterState;
    [SerializeField] private CharacterController characterController;

    [Header("Navigation")]
    [SerializeField] private float stoppingDistance = 1.5f;
    [SerializeField, Min(0f)] private float preciseStoppingDistance = 0.1f;
    [SerializeField] private float repathInterval = 0.2f;

    [Header("Agent Proxy")]
    [SerializeField] private LayerMask agentProxyObstacleLayer;
    [SerializeField, Min(0.1f)] private float agentProxySampleRadius = 1.5f;
    [SerializeField, Min(0f)] private float agentProxyGroundCheckDistance = 0.25f;

    [Header("Movement")]
    private bool sprintRequested;

    private NavMeshAgent agent;
    private RoleController roleController;
    private float repathTimer;
    private bool hasDestination;
    private Vector3 destination;
    private Vector3? chaseTraversalTarget;
    private bool isChaseApproach;
    private bool isParkourAlignmentActive;
    private Vector3 parkourAlignmentDirection;
    private Vector3 movementDirectionBeforeAlignment;
    private bool isParkourTraversalActive;
    private bool parkourRecoveryPending;
    private float pendingRecoverySampleRadius;
    private bool proxySyncFailed;
    private NavMeshPath characterPath;
    private NavMeshQueryFilter characterPathFilter;
    private Vector3[] characterPathCorners;
    private int characterPathCornerCount;
    private int characterPathCornerIndex;
    private bool characterPathValid;
    private bool pathUsesCharacterOrigin;
    private Vector3 parkourTravelDirection;
    private int navigationOriginFrame = -1;
    private Vector3 navigationOriginFeet;
    private Vector3 sampledNavigationOrigin;
    private bool navigationOriginFound;
    private bool navigationOriginGrounded;
    private NavMeshPath surfaceConnectionPath;
    private float nextSurfaceConnectionCheckTime;
    private Vector3 surfaceExitInitialDirection;
    private Vector3 surfaceExitProgressOrigin;
    private Vector3? surfaceExitLanding;
    private float surfaceExitElapsed;
    private int nextSurfaceExitDirection;
    private Vector3? surfaceReentryPoint;
    private float nextSurfaceReentrySearchTime;
    private float surfaceReentryProgressDistance;
    private float surfaceReentryElapsed;
    private Collider attachedObstacleSupport;
    private Vector3 proxyProgressOrigin;
    private float proxyStallElapsed;
    private float nextProxyRecoveryTime;
    public bool SprintRequested => sprintRequested;
    public bool HasDestination => hasDestination;
    public float PreciseStoppingDistance => preciseStoppingDistance;
    public bool IsWaitingForTraversal { get; private set; }
    public bool IsParkourTraversalActive => isParkourTraversalActive;
    public bool IsOnParkourSurface { get; private set; }
    public bool IsExitingParkourSurface { get; private set; }
    public bool IsReenteringNavMesh => surfaceReentryPoint.HasValue;
    public bool IsProxyDetached => isParkourTraversalActive || IsOnParkourSurface ||
        IsExitingParkourSurface || IsReenteringNavMesh || proxySyncFailed ||
        (characterController != null && !characterController.isGrounded);
    public Vector3 NavigationOrigin => TryGetNavigationOrigin(out Vector3 origin)
        ? origin : transform.position;
    public string DebugNavigationStatus { get; private set; } = "Starting";
    private bool HasNavigationDemand => hasDestination ||
        (roleController != null && roleController.CurrentRole != CharacterRole.None);

    private void Awake()
    {
        characterPath = new NavMeshPath();

        if (parkourDetector == null)
            parkourDetector = GetComponent<ParkourDetector>();

        if (characterState == null)
            characterState = GetComponent<CharacterState>();

        if (characterController == null)
            characterController = GetComponent<CharacterController>();

        agent = GetComponent<NavMeshAgent>();
        roleController = GetComponent<RoleController>();

        // NavMesh computes paths; CharacterMovement moves the character.
        agent.updatePosition = false;
        agent.updateRotation = false;
        // Links describe routes, while CharacterMovement and the parkour
        // executors perform the crossing and recover the proxy on landing.
        agent.autoTraverseOffMeshLink = false;
        agent.stoppingDistance = stoppingDistance;
    }

    private void Start()
    {
        if (movementIntent == null)
        {
            Debug.LogError(
                "AINavMeshDriver requires Movement Intent",
                this
            );

            enabled = false;
            return;
        }

        if (!agent.isOnNavMesh)
        {
            Debug.LogError(
                "AI NavMeshAgent is not positioned on a baked NavMesh.",
                this
            );

            enabled = false;
        }
    }

    private void Update()
    {
        if (GameplayPauseController.IsPaused)
            return;

        IsWaitingForTraversal = false;

        RefreshParkourLinkArea();
        if (UpdateParkourLink())
            return;

        // Planning continues while an executor owns physical movement.
        UpdateNavigationPath();

        if (isParkourTraversalActive)
        {
            DebugNavigationStatus = parkourRecoveryPending
                ? "Character planning; waiting for landing" : "Character planning; action executing";
            if (parkourRecoveryPending && IsCharacterGrounded())
                CompleteParkourRecovery(pendingRecoverySampleRadius);

            return;
        }

        // Parkour executors own physical movement while traversing an obstacle.
        if (characterState != null &&
            (characterState.CurrentState == LocomotionState.Vaulting ||
             characterState.CurrentState == LocomotionState.Climbing))
        {
            return;
        }

        if (isParkourAlignmentActive)
        {
            movementIntent.SetMovementIntent(
                Vector3.zero,
                parkourAlignmentDirection,
                sprintRequested);

            if (parkourDetector != null)
                parkourDetector.SetObstacleDetectionDirection(parkourAlignmentDirection);

            return;
        }

        // Keep the character moving through the air after leaving a parkour
        // surface. The NavMesh proxy must wait for landing before resyncing.
        if (characterController != null && !characterController.isGrounded)
        {
            DebugNavigationStatus = IsExitingParkourSurface
                ? "Exiting disconnected parkour surface; waiting for landing"
                : "Character planning; airborne movement preserved";
            if (IsReenteringNavMesh)
                StopNavigationIntent();
            else if (IsExitingParkourSurface)
                ContinueParkourTravel();

            if (agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                agent.velocity = Vector3.zero;
            }

            return;
        }

        proxySyncFailed = !SyncAgentProxyPosition();

        if (surfaceReentryPoint.HasValue)
        {
            proxyStallElapsed = 0f;
            Vector3 toReentry = surfaceReentryPoint.Value - transform.position;
            toReentry.y = 0f;
            float movementScale = Mathf.Clamp01(toReentry.magnitude / 0.35f);
            Vector3 facing = toReentry.normalized;
            movementIntent.SetMovementIntent(facing * movementScale, facing);
            DebugNavigationStatus = "Walking back onto same-surface NavMesh";
            return;
        }

        if (IsProxyDetached != pathUsesCharacterOrigin)
            UpdateNavigationPath();

        if (IsProxyDetached)
        {
            FollowCharacterPath();
            return;
        }

        parkourTravelDirection = Vector3.zero;

        if (!agent.enabled || !agent.isOnNavMesh)
        {
            DebugNavigationStatus = "Proxy off NavMesh; cannot calculate path";
            StopNavigationIntent();
            return;
        }

        if (!hasDestination)
        {
            DebugNavigationStatus = "No destination";
            StopNavigationIntent();
            if (attachedObstacleSupport != null && roleController != null && roleController.IsEvader)
                RecoverStalledProxy();
            else
                proxyStallElapsed = 0f;
            return;
        }

        proxyStallElapsed = 0f;
        if (TryWaitAtChaseApproach())
            return;

        if (agent.pathPending ||
            !agent.hasPath ||
            agent.pathStatus == NavMeshPathStatus.PathInvalid)
        {
            DebugNavigationStatus = "Waiting for navigation path";
            StopNavigationIntent();
            return;
        }

        bool partialPath = agent.pathStatus == NavMeshPathStatus.PathPartial;
        float arrivalDistance = partialPath ? 0.15f : agent.stoppingDistance;
        if (agent.remainingDistance <= arrivalDistance)
        {
            if (partialPath)
            {
                WaitForTraversalAtPathEnd();
                return;
            }
            DebugNavigationStatus = "Destination reached";
            StopNavigationIntent();
            return;
        }

        Vector3 direction = agent.steeringTarget - transform.position;
        direction.y = 0f;

        if (direction.sqrMagnitude < 0.001f)
            direction = GetDirectionPastReachedCorner();

        if (direction.sqrMagnitude < 0.001f)
        {
            if (partialPath)
            {
                WaitForTraversalAtPathEnd();
                return;
            }
            DebugNavigationStatus = "Waiting for steering target";
            StopNavigationIntent();
            return;
        }

        direction.Normalize();
        DebugNavigationStatus = partialPath ? "Following partial path toward traversal" : "Following path";

        movementIntent.SetMovementIntent(
            direction,
            direction,
            sprintRequested
        );

        if (parkourDetector != null)
        {
            parkourDetector.SetObstacleDetectionDirection(direction);
        }
    }

    private Vector3 GetDirectionPastReachedCorner()
    {
        // The motor drives the capsule and the proxy is synced from its pose.
        // Keep moving at a reached corner if the native proxy still reports it.
        Vector3[] corners = agent.path.corners;
        for (int index = 1; index < corners.Length; index++)
        {
            Vector3 direction = corners[index] - transform.position;
            direction.y = 0f;
            if (direction.sqrMagnitude > 0.15f * 0.15f)
                return direction;
        }
        return Vector3.zero;
    }

    private void UpdateNavigationPath()
    {
        // A complete path on an isolated obstacle top cannot take us off it.
        // Finish the physical traversal before selecting another local route.
        if (IsExitingParkourSurface || IsReenteringNavMesh)
            return;

        bool useCharacterOrigin = IsProxyDetached;
        if (pathUsesCharacterOrigin != useCharacterOrigin)
        {
            pathUsesCharacterOrigin = useCharacterOrigin;
            characterPathValid = false;
            repathTimer = 0f;
            if (useCharacterOrigin && agent != null && agent.enabled && agent.isOnNavMesh)
            {
                agent.isStopped = true;
                if (!agent.isOnOffMeshLink)
                    agent.ResetPath();
            }
        }

        if (agent == null || !agent.enabled || !hasDestination)
            return;

        repathTimer -= Time.deltaTime;
        if (repathTimer > 0f)
            return;

        if (useCharacterOrigin)
        {
            // Script reload during Play Mode can clear this native object
            // without calling Awake again.
            characterPath ??= new NavMeshPath();
            characterPathValid = TryCalculateNavigationPath(destination, characterPath) &&
                characterPath.status != NavMeshPathStatus.PathInvalid;
            characterPathCornerCount = characterPathValid
                ? NavMeshPathUtility.ReadCorners(characterPath, ref characterPathCorners) : 0;
            // Corner zero is the sampled start, which may be below/behind the
            // character. Never steer back to that projected start point.
            characterPathCornerIndex = characterPathCornerCount > 1 ? 1 : 0;
        }
        else if (agent.isOnNavMesh && !agent.pathPending)
        {
            agent.SetDestination(destination);
        }
        repathTimer = repathInterval;
    }

    public bool TryGetNavigationOrigin(out Vector3 origin)
    {
        origin = transform.position;
        if (agent == null || !agent.enabled)
            return false;

        if (!IsProxyDetached)
        {
            if (!agent.isOnNavMesh)
                return false;
            origin = agent.nextPosition;
            return true;
        }

        Vector3 feet = transform.position +
            CharacterControllerGeometry.GetWorldBottomOffset(characterController);
        bool grounded = IsCharacterGrounded();
        if (navigationOriginFrame != Time.frameCount || navigationOriginFeet != feet ||
            navigationOriginGrounded != grounded)
        {
            navigationOriginFrame = Time.frameCount;
            navigationOriginFeet = feet;
            navigationOriginGrounded = grounded;
            var filter = new NavMeshQueryFilter
            {
                agentTypeID = agent.agentTypeID,
                areaMask = agent.areaMask
            };
            NavMeshHit hit = default;
            if (grounded)
            {
                // A grounded route must start on the surface the capsule can
                // actually reach. Keep the NavMesh below for airborne planning.
                navigationOriginFound = TryGetGroundSupport(feet, out RaycastHit support) &&
                    TrySampleSupportedNavMesh(feet, support, agentProxySampleRadius, out hit);
            }
            else
            {
                navigationOriginFound = NavMesh.SamplePosition(
                    feet, out hit, agentProxySampleRadius, filter);
                if (!navigationOriginFound && agent.isOnNavMesh)
                {
                    Vector3 projectedFeet = feet;
                    projectedFeet.y = agent.nextPosition.y;
                    navigationOriginFound = NavMesh.SamplePosition(
                        projectedFeet, out hit, agentProxySampleRadius, filter);
                }
            }

            sampledNavigationOrigin = navigationOriginFound ? hit.position : feet;
        }

        origin = sampledNavigationOrigin;
        return navigationOriginFound;
    }

    public bool TryCalculateNavigationPath(Vector3 target, NavMeshPath path)
    {
        if (!TryGetNavigationOrigin(out Vector3 origin))
            return false;

        if (!IsProxyDetached)
            return agent.CalculatePath(target, path);

        characterPathFilter.agentTypeID = agent.agentTypeID;
        characterPathFilter.areaMask = agent.areaMask;
        for (int area = 0; area < 32; area++)
            characterPathFilter.SetAreaCost(area, agent.GetAreaCost(area));

        return NavMesh.CalculatePath(origin, target, characterPathFilter, path);
    }

    private void FollowCharacterPath()
    {
        if (IsExitingParkourSurface)
        {
            proxyStallElapsed = 0f;
            FollowParkourSurfaceExit();
            return;
        }

        if (TryWaitAtChaseApproach())
            return;

        if (!hasDestination || !characterPathValid || characterPathCornerCount == 0)
        {
            DebugNavigationStatus = "No character path; continuing traversal and retrying";
            ContinueParkourTravel();
            RecoverStalledProxy();
            return;
        }

        // A singleton partial path contains only the sampled start. It may
        // project below/behind a detached character; it is not a waypoint.
        if (characterPath.status == NavMeshPathStatus.PathPartial && characterPathCornerCount < 2)
        {
            proxyStallElapsed = 0f;
            WaitForTraversalAtPathEnd();
            return;
        }

        while (characterPathCornerIndex < characterPathCornerCount)
        {
            Vector3 corner = characterPathCorners[characterPathCornerIndex];
            Vector3 direction = corner - transform.position;
            direction.y = 0f;
            bool lastCorner = characterPathCornerIndex == characterPathCornerCount - 1;
            bool partialPath = characterPath.status == NavMeshPathStatus.PathPartial;
            float arrivalDistance = lastCorner
                ? (partialPath ? 0.15f : Mathf.Max(0.05f, agent.stoppingDistance)) : Mathf.Max(0.1f, agent.radius);

            if (direction.sqrMagnitude > arrivalDistance * arrivalDistance)
            {
                direction.Normalize();
                movementIntent.SetMovementIntent(direction, direction, sprintRequested);
                if (parkourDetector != null)
                    parkourDetector.SetObstacleDetectionDirection(direction);
                DebugNavigationStatus = partialPath
                    ? "Following partial path from character" : "Following path from character";
                proxyStallElapsed = 0f;
                return;
            }

            if (lastCorner)
            {
                if (partialPath)
                {
                    proxyStallElapsed = 0f;
                    WaitForTraversalAtPathEnd();
                    return;
                }
                Vector3 feet = transform.position +
                    CharacterControllerGeometry.GetWorldBottomOffset(characterController);
                if (Mathf.Abs(feet.y - corner.y) <= agentProxyGroundCheckDistance)
                {
                    proxyStallElapsed = 0f;
                    DebugNavigationStatus = "Character reached destination";
                    StopNavigationIntent();
                }
                else
                {
                    DebugNavigationStatus = "Above destination; continuing traversal";
                    ContinueParkourTravel();
                    RecoverStalledProxy();
                }
                return;
            }

            characterPathCornerIndex++;
        }
    }

    private void RecoverStalledProxy()
    {
        if (!HasNavigationDemand || Time.time < nextProxyRecoveryTime)
            return;

        if (proxyStallElapsed <= 0f ||
            HorizontalDistance(proxyProgressOrigin, transform.position) >= SurfaceExitProgressDistance ||
            Mathf.Abs(transform.position.y - proxyProgressOrigin.y) >= SurfaceExitProgressDistance)
        {
            proxyProgressOrigin = transform.position;
            proxyStallElapsed = 0f;
        }

        proxyStallElapsed += Time.deltaTime;
        if (proxyStallElapsed < SurfaceExitStallSeconds)
            return;

        proxyStallElapsed = 0f;
        nextProxyRecoveryTime = Time.time + SurfaceExitRetrySeconds;
        Vector3 feet = CharacterFeet;
        if (!TryGetGroundSupport(feet, out _) && !HasGroundedParkourFootContact())
            return;

        surfaceExitInitialDirection = parkourTravelDirection.sqrMagnitude > 0.001f
            ? parkourTravelDirection : transform.forward;
        surfaceExitInitialDirection.y = 0f;
        surfaceExitInitialDirection.Normalize();
        nextSurfaceExitDirection = 0;
        FindAlternativeSurfaceExit(requireDrop: true);
        if (surfaceExitLanding.HasValue)
        {
            SetParkourSurfaceExit(true, surfaceExitLanding);
            DebugNavigationStatus = "Taking checked drop from stalled proxy";
        }
    }

    private bool HasGroundedParkourFootContact()
    {
        if (!IsCharacterGrounded())
            return false;

        // A round foot can rest on a rail between all the support rays.
        // This contact only permits the checked drop search, never proxy sync.
        CharacterControllerGeometry.GetCapsulePoints(characterController,
            transform.TransformPoint(characterController.center), out _, out Vector3 bottom, out float radius);
        float lift = Mathf.Max(0.12f, characterController.skinWidth * 2f);
        return Physics.SphereCast(bottom + Vector3.up * lift, Mathf.Max(0.05f, radius - characterController.skinWidth),
            Vector3.down, out RaycastHit contact, lift + agentProxyGroundCheckDistance,
            GroundProbeMask & agentProxyObstacleLayer.value, QueryTriggerInteraction.Ignore) &&
            contact.normal.y > 0.1f;
    }

    private void ContinueParkourTravel()
    {
        // A recovery heading is only validated as far as its landing.
        if (IsExitingParkourSurface && surfaceExitLanding.HasValue &&
            Vector3.Dot(surfaceExitLanding.Value - transform.position, parkourTravelDirection) <= 0.05f)
        {
            StopNavigationIntent();
            return;
        }

        if (parkourTravelDirection.sqrMagnitude > 0.001f)
        {
            movementIntent.SetMovementIntent(
                parkourTravelDirection, parkourTravelDirection, sprintRequested && !surfaceExitLanding.HasValue);
            if (parkourDetector != null)
                parkourDetector.SetObstacleDetectionDirection(parkourTravelDirection);
        }
    }

    private void FollowParkourSurfaceExit()
    {
        bool hasDirection = parkourTravelDirection.sqrMagnitude > 0.001f;
        if (hasDirection &&
            Vector3.Dot(transform.position - surfaceExitProgressOrigin, parkourTravelDirection) >= SurfaceExitProgressDistance)
        {
            surfaceExitProgressOrigin = transform.position;
            surfaceExitElapsed = 0f;
        }

        surfaceExitElapsed += Time.deltaTime;
        if (surfaceExitElapsed >= (hasDirection ? SurfaceExitStallSeconds : SurfaceExitRetrySeconds))
        {
            surfaceExitElapsed = 0f;
            surfaceExitProgressOrigin = transform.position;
            if (!hasDirection)
                nextSurfaceExitDirection = 0;

            parkourTravelDirection = Vector3.zero;
            surfaceExitLanding = null;
            FindAlternativeSurfaceExit();
        }

        if (parkourTravelDirection.sqrMagnitude <= 0.001f)
        {
            DebugNavigationStatus = "Parkour exit blocked; waiting for a safe landing route";
            StopNavigationIntent();
            return;
        }

        DebugNavigationStatus = surfaceExitLanding.HasValue
            ? "Taking alternate parkour surface exit" : "Exiting disconnected parkour surface";
        ContinueParkourTravel();
    }

    private void FindAlternativeSurfaceExit(bool requireDrop = false)
    {
        Vector3 feet = transform.position + CharacterControllerGeometry.GetWorldBottomOffset(characterController);
        CharacterControllerGeometry.GetCapsulePoints(characterController,
            transform.TransformPoint(characterController.center), out Vector3 capsuleTop, out Vector3 capsuleBottom,
            out float radius);
        float probeRadius = Mathf.Max(0.05f, radius - characterController.skinWidth);
        int collisionMask = Physics.DefaultRaycastLayers & ~(1 << gameObject.layer);
        float step = Mathf.Max(0.5f, radius * 0.75f);
        float probeLift = Mathf.Max(0.05f, characterController.skinWidth);
        float minimumGroundNormal = Mathf.Cos(characterController.slopeLimit * Mathf.Deg2Rad);

        while (nextSurfaceExitDirection < SurfaceExitSearchAngles.Length)
        {
            float angle = SurfaceExitSearchAngles[nextSurfaceExitDirection++];
            Vector3 direction = Quaternion.AngleAxis(angle, Vector3.up) * surfaceExitInitialDirection;
            float clearDistance = step * 10f;
            if (Physics.CapsuleCast(capsuleTop, capsuleBottom, probeRadius, direction, out RaycastHit blocker,
                    clearDistance, collisionMask, QueryTriggerInteraction.Ignore))
                clearDistance = blocker.distance - probeLift;

            for (float distance = step; distance <= clearDistance; distance += step)
            {
                Vector3 offset = direction * distance;
                if (!Physics.Raycast(feet + offset + Vector3.up * probeLift, Vector3.down, out RaycastHit support,
                        SurfaceExitMaxDrop + probeLift, collisionMask, QueryTriggerInteraction.Ignore))
                    break;

                if ((agentProxyObstacleLayer.value & (1 << support.collider.gameObject.layer)) != 0)
                    continue;

                float drop = Mathf.Max(0f, feet.y - support.point.y);
                if (requireDrop && drop <= agentProxyGroundCheckDistance)
                    continue;

                // The capsule may brush the platform while stepping off. Check the
                // fall corridor once the projected landing clears the top edge.
                if (drop > probeLift && Physics.CapsuleCast(capsuleTop + offset, capsuleBottom + offset,
                        probeRadius, Vector3.down, out _, drop - probeLift, collisionMask, QueryTriggerInteraction.Ignore))
                    continue;

                if (support.normal.y < minimumGroundNormal ||
                    !TrySampleLandingPosition(support.point, agentProxySampleRadius, out _))
                    break;

                parkourTravelDirection = direction;
                surfaceExitLanding = support.point;
                return;
            }
        }
    }

    private bool TryWaitAtChaseApproach()
    {
        if (!hasDestination || !isChaseApproach ||
            HorizontalDistance(CharacterFeet, destination) > Mathf.Max(0.15f, agent.stoppingDistance) ||
            Mathf.Abs(CharacterFeet.y - destination.y) > SurfaceReentryHeightTolerance)
            return false;

        WaitForTraversalAtPathEnd(partialPath: false);
        return true;
    }

    private void WaitForTraversalAtPathEnd(bool partialPath = true)
    {
        // A partial endpoint is the edge of reachable navigation, not arrival
        // at the requested destination. Keep planning and let the existing
        // detector/evaluators authorize a physical crossing. Never walk blindly
        // beyond the NavMesh toward a wall, drop, or unsupported gap.
        DebugNavigationStatus = partialPath
            ? "Partial path end; waiting for parkour" : "Chase approach reached; waiting for parkour";
        IsWaitingForTraversal = true;
        Vector3 direction = (chaseTraversalTarget ?? destination) - transform.position;
        direction.y = 0f;
        direction = direction.sqrMagnitude > 0.001f ? direction.normalized : transform.forward;
        // Waiting must allow stamina to regenerate. Action arbitration can
        // still authorize a validated crossing and charge its normal cost.
        movementIntent.SetMovementIntent(Vector3.zero, direction, false);
        if (parkourDetector != null)
            parkourDetector.SetObstacleDetectionDirection(direction);
    }

    private void OnDrawGizmosSelected()
    {
        if (Application.isPlaying && IsExitingParkourSurface)
        {
            Gizmos.color = Color.yellow;
            Gizmos.DrawRay(transform.position, parkourTravelDirection * 3f);
            return;
        }

        if (!Application.isPlaying || !IsProxyDetached || !characterPathValid ||
            characterPathCornerCount == 0)
            return;

        Gizmos.color = Color.magenta;
        Gizmos.DrawSphere(characterPathCorners[0], 0.15f);
        for (int i = 1; i < characterPathCornerCount; i++)
            Gizmos.DrawLine(characterPathCorners[i - 1], characterPathCorners[i]);

        if (characterPathCornerIndex < characterPathCornerCount)
            Gizmos.DrawLine(transform.position, characterPathCorners[characterPathCornerIndex]);
    }

    public void SetDestination(Vector3 newDestination)
    {
        SetDestination(newDestination, stoppingDistance);
    }

    public void SetPreciseDestination(Vector3 newDestination)
    {
        SetDestination(newDestination, preciseStoppingDistance);
    }

    public void SetChaseDestination(Vector3 waypoint, Vector3 targetFeet, bool approach)
    {
        SetDestination(waypoint, approach ? preciseStoppingDistance : stoppingDistance);
        chaseTraversalTarget = targetFeet;
        isChaseApproach = approach;
    }

    public void BeginParkourAlignment(Vector3 direction)
    {
        if (IsExitingParkourSurface)
            return;

        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
            return;

        if (!isParkourAlignmentActive && movementIntent != null)
        {
            movementDirectionBeforeAlignment =
                movementIntent.MovementDirection;
        }

        parkourAlignmentDirection = direction.normalized;
        isParkourAlignmentActive = true;

        if (agent != null && agent.enabled && agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
        }

        movementIntent.SetMovementIntent(
            Vector3.zero,
            parkourAlignmentDirection,
            sprintRequested);

        if (parkourDetector != null)
            parkourDetector.SetObstacleDetectionDirection(parkourAlignmentDirection);
    }

    public void EndParkourAlignment()
    {
        if (!isParkourAlignmentActive)
            return;

        Vector3 alignedDirection = parkourAlignmentDirection;
        isParkourAlignmentActive = false;
        parkourAlignmentDirection = Vector3.zero;
        repathTimer = 0f;

        if (movementIntent != null)
        {
            movementIntent.SetMovementIntent(
                movementDirectionBeforeAlignment,
                alignedDirection,
                sprintRequested);
        }

        movementDirectionBeforeAlignment = Vector3.zero;

        if (IsExitingParkourSurface)
            ContinueParkourTravel();

        if (agent != null && agent.enabled && agent.isOnNavMesh && !IsProxyDetached)
            agent.isStopped = false;
    }

    private void SetDestination(Vector3 newDestination, float arrivalDistance)
    {
        chaseTraversalTarget = null;
        isChaseApproach = false;
        if (!hasDestination || (destination - newDestination).sqrMagnitude > 0.0001f)
        {
            characterPathValid = false;
            repathTimer = 0f;
        }
        destination = newDestination;
        hasDestination = true;

        if (agent != null)
            agent.stoppingDistance = Mathf.Max(0f, arrivalDistance);
    }

    public void ClearDestination()
    {
        IsWaitingForTraversal = false;
        // A retarget can abandon the approach. A physical crossing already
        // underway needs its remaining movement and landing recovery.
        bool finishingLink = IsUsingParkourLink && (linkMoving || isParkourTraversalActive);
        if (!finishingLink)
            CancelParkourLink();
        EndParkourAlignment();
        SetParkourSurfaceExit(false);
        surfaceReentryPoint = null;
        nextSurfaceReentrySearchTime = 0f;
        proxyStallElapsed = 0f;
        nextProxyRecoveryTime = 0f;
        nextSurfaceConnectionCheckTime = 0f;
        parkourTravelDirection = Vector3.zero;
        sprintRequested = false;

        ResetNavigationDestination();
        if (movementIntent != null && !finishingLink)
            StopNavigationIntent();
    }

    // A failed tactical search releases its waypoint without restarting
    // physical recovery, which may need several decision ticks to finish.
    public void ClearTacticalDestination()
    {
        if (hasDestination)
            ResetNavigationDestination();
    }

    private void ResetNavigationDestination()
    {
        hasDestination = false;
        chaseTraversalTarget = null;
        isChaseApproach = false;
        characterPathValid = false;
        if (agent != null)
        {
            if (!IsUsingParkourLink && agent.isOnNavMesh && !agent.isOnOffMeshLink)
                agent.ResetPath();

            agent.stoppingDistance = stoppingDistance;
        }
    }

    public void ResetForSpawn(Vector3 feet)
    {
        CancelParkourLink();
        RestoreParkourLinkArea();
        ClearDestination();
        isParkourTraversalActive = false;
        parkourRecoveryPending = false;
        IsOnParkourSurface = false;
        attachedObstacleSupport = null;
        navigationOriginFrame = -1;
        repathTimer = 0f;
        movementIntent.SetMovementIntent(Vector3.zero, transform.forward);
        movementIntent.SetJumpPressed(false);

        Vector3 rootPosition = transform.position;
        NavMeshQueryFilter filter = new NavMeshQueryFilter
        {
            agentTypeID = agent.agentTypeID,
            areaMask = agent.areaMask
        };
        proxySyncFailed = !NavMesh.SamplePosition(feet, out NavMeshHit hit, agentProxySampleRadius, filter)
            || !agent.Warp(hit.position);
        transform.position = rootPosition;
        if (proxySyncFailed)
        {
            Debug.LogWarning($"No NavMesh at spawn point {feet}.", this);
            return;
        }

        agent.ResetPath();
        agent.velocity = Vector3.zero;
        agent.isStopped = false;
    }

    private void OnDisable()
    {
        CancelParkourLink();
        RestoreParkourLinkArea();
        surfaceReentryPoint = null;
        proxyStallElapsed = 0f;
        nextProxyRecoveryTime = 0f;
        EndParkourAlignment();
        if (movementIntent != null)
            StopNavigationIntent();
        sprintRequested = false;
    }

    public void SetSprintIntent(bool shouldSprint)
    {
        sprintRequested = shouldSprint;
    }

    public void SetParkourMovementIntent(Vector3 direction)
    {
        if (isParkourAlignmentActive)
        {
            movementIntent.SetMovementIntent(
                Vector3.zero,
                parkourAlignmentDirection,
                sprintRequested);
            return;
        }

        direction.y = 0f;
        if (direction.sqrMagnitude <= 0.001f)
        {
            StopNavigationIntent();
            return;
        }

        direction.Normalize();
        parkourTravelDirection = direction;
        movementIntent.SetMovementIntent(direction, direction, sprintRequested);
        if (parkourDetector != null)
            parkourDetector.SetObstacleDetectionDirection(direction);
    }

    public void BeginParkourTraversal()
    {
        SetParkourSurfaceExit(false);
        surfaceReentryPoint = null;
        nextSurfaceReentrySearchTime = 0f;
        attachedObstacleSupport = null;
        proxyStallElapsed = 0f;
        nextProxyRecoveryTime = 0f;
        nextSurfaceConnectionCheckTime = 0f;
        parkourTravelDirection = movementIntent.MovementDirection;
        if (parkourTravelDirection.sqrMagnitude <= 0.001f)
            parkourTravelDirection = transform.forward;
        parkourTravelDirection.y = 0f;
        parkourTravelDirection.Normalize();
        parkourRecoveryPending = false;
        isParkourTraversalActive = true;

        if (agent == null || !agent.enabled || !agent.isOnNavMesh)
            return;

        agent.isStopped = true;
        agent.velocity = Vector3.zero;
    }

    public bool RecoverAfterParkour(float sampleRadius)
    {
        if (agent == null || !agent.enabled || !gameObject.activeInHierarchy)
        {
            parkourRecoveryPending = false;
            isParkourTraversalActive = false;
            return false;
        }

        // Executors can finish their timed trajectory while the character is
        // still falling. Keep the proxy paused and leave movement intent alone
        // until the CharacterController confirms a real landing.
        if (!IsCharacterGrounded())
        {
            pendingRecoverySampleRadius = sampleRadius;
            parkourRecoveryPending = true;
            isParkourTraversalActive = true;
            return true;
        }

        return CompleteParkourRecovery(sampleRadius);
    }

    private bool CompleteParkourRecovery(float sampleRadius)
    {
        if (activeParkourLink != null)
            return FinishParkourLink();

        parkourRecoveryPending = false;
        bool synced = SyncAgentProxyPosition(sampleRadius);
        proxySyncFailed = !synced;
        if (agent.isOnNavMesh && !agent.isOnOffMeshLink)
            agent.ResetPath();
        repathTimer = 0f;

        if (movementIntent != null && synced && !IsOnParkourSurface)
            movementIntent.StopMovement();

        if (synced)
            agent.isStopped = IsOnParkourSurface;

        isParkourTraversalActive = false;
        return synced || IsOnParkourSurface || IsReenteringNavMesh;
    }

    private bool IsCharacterGrounded()
    {
        return characterController != null && characterController.isGrounded;
    }

    private bool SyncAgentProxyPosition(float sampleRadius = -1f)
    {
        Vector3 feetPosition = transform.position +
            CharacterControllerGeometry.GetWorldBottomOffset(characterController);
        bool hasGroundSupport = TryGetGroundSupport(feetPosition, out RaycastHit groundHit);
        bool standingOnObstacle = hasGroundSupport &&
            (agentProxyObstacleLayer.value & (1 << groundHit.collider.gameObject.layer)) != 0;

        if (agent == null || !agent.enabled)
            return false;

        float proxySampleRadius = sampleRadius > 0f
            ? sampleRadius
            : agentProxySampleRadius;

        if (hasGroundSupport)
        {
            if (attachedObstacleSupport != groundHit.collider)
                attachedObstacleSupport = null;

            // Ordinary ground tracking may use the wider landing sample. During
            // recovery that sample would bind to the edge before our feet got there.
            if ((!standingOnObstacle && !IsProxyDetached &&
                    TrySampleSupportedNavMesh(feetPosition, groundHit,
                        Mathf.Min(proxySampleRadius, Mathf.Max(0.1f, agent.radius)), out NavMeshHit landingHit) &&
                    TryReattachProxyAtLanding(landingHit)) ||
                TryReattachOnSupportedNavMesh(feetPosition, groundHit, standingOnObstacle))
            {
                IsOnParkourSurface = false;
                attachedObstacleSupport = standingOnObstacle ? groundHit.collider : null;
                surfaceReentryPoint = null;
                SetParkourSurfaceExit(false);
                nextSurfaceConnectionCheckTime = 0f;
                return true;
            }

            if (TryWalkBackToNavMesh(feetPosition, groundHit, proxySampleRadius))
            {
                IsOnParkourSurface = standingOnObstacle;
                if (agent.isOnNavMesh)
                {
                    agent.isStopped = true;
                    agent.velocity = Vector3.zero;
                }
                return false;
            }
        }
        else if (IsReenteringNavMesh)
        {
            surfaceReentryPoint = null;
            nextSurfaceReentrySearchTime = Time.time + SurfaceExitRetrySeconds;
            StopNavigationIntent();
        }

        IsOnParkourSurface = standingOnObstacle;
        if (!agent.isOnNavMesh)
            return false;

        // A missed edge ray or an unsafe landing sample must not release the
        // exit direction. Keep it until the proxy really reconnects at landing.
        if (!standingOnObstacle)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
            return false;
        }

        UpdateParkourSurfaceExit(feetPosition, groundHit);
        Vector3 sampleOrigin = feetPosition;
        sampleOrigin.y = agent.nextPosition.y;

        if (!TryFindSafeProxyPosition(
                sampleOrigin,
                proxySampleRadius,
                out NavMeshHit hit))
        {
            agent.isStopped = true;
            return false;
        }

        agent.nextPosition = hit.position;
        // nextPosition is constrained by connectivity; assignment alone does
        // not prove that the proxy reached a different NavMesh floor/island.
        if (Vector3.Distance(agent.nextPosition, hit.position) > proxySampleRadius)
        {
            agent.isStopped = true;
            return false;
        }

        agent.isStopped = true;
        agent.velocity = Vector3.zero;
        return true;
    }

    private float SurfaceReentryHeightTolerance =>
        agentProxyGroundCheckDistance + characterController.skinWidth * 2f;

    private float SurfaceReentryArrivalDistance => Mathf.Max(0.08f, characterController.skinWidth);

    private int GroundProbeMask => Physics.DefaultRaycastLayers & ~(1 << gameObject.layer);

    private float MinimumGroundNormal =>
        Mathf.Cos(Mathf.Min(89f, characterController.slopeLimit) * Mathf.Deg2Rad);

    private bool TryGetGroundSupport(Vector3 feet, out RaycastHit support)
    {
        support = default;
        if (!IsCharacterGrounded())
            return false;

        float lift = Mathf.Max(0.05f, characterController.skinWidth * 2f);
        float minimumGroundNormal = MinimumGroundNormal;
        Vector3 origin = feet + Vector3.up * lift;
        bool centerSupports = Physics.Raycast(origin, Vector3.down, out support, agentProxyGroundCheckDistance + lift,
            GroundProbeMask, QueryTriggerInteraction.Ignore) && support.normal.y >= minimumGroundNormal;
        float nearestHeight = centerSupports ? Mathf.Abs(support.point.y - feet.y) : float.PositiveInfinity;
        if (nearestHeight <= lift)
            return true;

        // The capsule may still be grounded on a lip outside the center ray.
        // Keep these checks short and inside its footprint.
        Vector3 scale = characterController.transform.lossyScale;
        float horizontalScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float inset = Mathf.Max(0.01f, (characterController.radius - characterController.skinWidth) * horizontalScale);
        for (int i = 0; i < 16; i++)
        {
            float probeDistance = i < 8 ? inset * 0.8f : inset * 0.4f;
            Vector3 offset = Quaternion.AngleAxis((i % 8) * 45f, Vector3.up) * Vector3.forward * probeDistance;
            if (!Physics.Raycast(origin + offset, Vector3.down, out RaycastHit candidate,
                    agentProxyGroundCheckDistance + lift, GroundProbeMask, QueryTriggerInteraction.Ignore) ||
                candidate.normal.y < minimumGroundNormal)
                continue;

            float height = Mathf.Abs(candidate.point.y - feet.y);
            if (height < nearestHeight)
            {
                nearestHeight = height;
                support = candidate;
            }
        }

        return nearestHeight < float.PositiveInfinity;
    }

    private bool TryReattachOnSupportedNavMesh(Vector3 feet, RaycastHit support, bool standingOnObstacle)
    {
        bool needsObstacleRoute = standingOnObstacle && !IsReenteringNavMesh && attachedObstacleSupport == null;
        if (needsObstacleRoute && (!HasNavigationDemand || Time.time < nextSurfaceReentrySearchTime ||
                (!hasDestination && !agent.isOnNavMesh)))
            return false;

        if (!TrySampleSupportedNavMesh(feet, support, SurfaceReentryHeightTolerance, out NavMeshHit hit) ||
            HorizontalDistance(feet, hit.position) > SurfaceReentryArrivalDistance)
            return false;

        if (needsObstacleRoute)
        {
            // A landing already on an isolated baked top may still need the
            // ordinary drop recovery if there is no usable route there.
            surfaceConnectionPath ??= new NavMeshPath();
            var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
            Vector3 routeTarget = hasDestination ? destination : agent.nextPosition;
            if (!NavMesh.CalculatePath(hit.position, routeTarget, filter, surfaceConnectionPath) ||
                surfaceConnectionPath.status != NavMeshPathStatus.PathComplete)
                return false;
        }

        return TryReattachProxyAtLanding(hit);
    }

    private bool TryWalkBackToNavMesh(Vector3 feet, RaycastHit support, float sampleRadius)
    {
        if (surfaceReentryPoint.HasValue)
        {
            Vector3 target = surfaceReentryPoint.Value;
            float distance = HorizontalDistance(feet, target);
            if (surfaceReentryProgressDistance - distance >= SurfaceExitProgressDistance)
            {
                surfaceReentryProgressDistance = distance;
                surfaceReentryElapsed = 0f;
            }

            surfaceReentryElapsed += Time.deltaTime;
            if (surfaceReentryElapsed < SurfaceExitStallSeconds)
            {
                if (Time.time < nextSurfaceReentrySearchTime)
                    return true;

                nextSurfaceReentrySearchTime = Time.time + Mathf.Max(0.05f, repathInterval);
                if (CanWalkAcrossSurface(feet, support, target))
                    return true;
            }

            surfaceReentryPoint = null;
            nextSurfaceReentrySearchTime = Time.time + SurfaceExitRetrySeconds;
            StopNavigationIntent();
            return false;
        }

        if (Time.time < nextSurfaceReentrySearchTime ||
            (!HasNavigationDemand && !isParkourTraversalActive && !IsExitingParkourSurface))
            return false;

        nextSurfaceReentrySearchTime = Time.time + Mathf.Max(0.05f, repathInterval);
        var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
        for (int i = 0; i <= 8; i++)
        {
            Vector3 probe = feet;
            float radius = sampleRadius;
            if (i > 0)
            {
                radius *= 0.5f;
                probe += Quaternion.AngleAxis((i - 1) * 45f, Vector3.up) * Vector3.forward * radius;
            }

            probe = ProjectToSupportPlane(probe, support);
            if (!NavMesh.SamplePosition(probe, out NavMeshHit hit, radius, filter))
                continue;

            float distance = HorizontalDistance(feet, hit.position);
            if (distance > sampleRadius || !CanWalkAcrossSurface(feet, support, hit.position))
                continue;

            if (distance <= SurfaceReentryArrivalDistance)
                return false;

            surfaceReentryPoint = hit.position;
            surfaceReentryProgressDistance = distance;
            surfaceReentryElapsed = 0f;
            return true;
        }

        return false;
    }

    private bool TrySampleSupportedNavMesh(Vector3 feet, RaycastHit support, float radius, out NavMeshHit hit)
    {
        var filter = new NavMeshQueryFilter { agentTypeID = agent.agentTypeID, areaMask = agent.areaMask };
        return NavMesh.SamplePosition(ProjectToSupportPlane(feet, support), out hit, radius, filter) &&
            CanWalkAcrossSurface(feet, support, hit.position);
    }

    private static Vector3 ProjectToSupportPlane(Vector3 point, RaycastHit support)
    {
        Vector3 offset = point - support.point;
        point.y = support.point.y -
            (support.normal.x * offset.x + support.normal.z * offset.z) / support.normal.y;
        return point;
    }

    private bool CanWalkAcrossSurface(Vector3 feet, RaycastHit initialSupport, Vector3 navPoint)
    {
        Vector3 offset = navPoint - feet;
        offset.y = 0f;
        float distance = offset.magnitude;
        CharacterControllerGeometry.GetCapsulePoints(characterController,
            transform.TransformPoint(characterController.center), out Vector3 capsuleTop,
            out Vector3 capsuleBottom, out float radius);
        float probeRadius = Mathf.Max(0.05f, radius - characterController.skinWidth);
        float minimumGroundNormal = MinimumGroundNormal;
        int steps = Mathf.Max(1, Mathf.CeilToInt(distance / Mathf.Clamp(radius * 0.5f, 0.1f, 0.25f)));
        float walkableRise = distance / steps * Mathf.Tan(Mathf.Min(89f, characterController.slopeLimit) * Mathf.Deg2Rad);
        float stepHeight = Mathf.Max(0.05f,
            Mathf.Max(characterController.stepOffset, walkableRise) + characterController.skinWidth);
        float edgeDistance = HorizontalDistance(feet, initialSupport.point);
        RaycastHit support = initialSupport;
        Vector3 previousCapsuleOffset = Vector3.zero;

        for (int step = 1; step <= steps; step++)
        {
            Vector3 position = ProjectToSupportPlane(feet + offset * ((float)step / steps), support);
            if (Physics.Raycast(position + Vector3.up * stepHeight, Vector3.down, out RaycastHit nextSupport,
                    stepHeight * 2f, GroundProbeMask, QueryTriggerInteraction.Ignore))
            {
                if (nextSupport.normal.y < minimumGroundNormal ||
                    (edgeDistance <= 0.001f && Mathf.Abs(nextSupport.point.y - support.point.y) > stepHeight))
                    return false;
                support = nextSupport;
                edgeDistance = 0f;
                position.y = support.point.y;
            }
            else
            {
                // From an offset contact, the initial steps can move inward
                // within the supported footprint. The endpoint needs support
                // under its center, and later gaps are always rejected.
                float nextEdgeDistance = HorizontalDistance(position, initialSupport.point);
                if (step == steps || nextEdgeDistance >= edgeDistance)
                    return false;
                edgeDistance = nextEdgeDistance;
            }

            // Lift a standing capsule just enough for its round base to clear
            // the slope, then sweep the body's actual 3D approach to this pose.
            position.y += probeRadius * (1f / support.normal.y - 1f);
            Vector3 capsuleOffset = position - feet;
            Vector3 movement = capsuleOffset - previousCapsuleOffset;
            float movementDistance = movement.magnitude;
            if (movementDistance > 0.001f && Physics.CapsuleCast(capsuleTop + previousCapsuleOffset,
                    capsuleBottom + previousCapsuleOffset, probeRadius, movement / movementDistance,
                    out _, movementDistance, GroundProbeMask, QueryTriggerInteraction.Ignore))
                return false;
            if (Physics.CheckCapsule(capsuleTop + capsuleOffset, capsuleBottom + capsuleOffset,
                    probeRadius, GroundProbeMask, QueryTriggerInteraction.Ignore))
                return false;
            previousCapsuleOffset = capsuleOffset;
        }

        float navHeight = navPoint.y - support.point.y;
        float maxBelowSupport = Mathf.Max(0.1f, agentProxyGroundCheckDistance * 0.5f + characterController.skinWidth);
        return navHeight >= -maxBelowSupport && navHeight <= SurfaceReentryHeightTolerance;
    }

    private static float HorizontalDistance(Vector3 from, Vector3 to)
    {
        Vector3 delta = to - from;
        delta.y = 0f;
        return delta.magnitude;
    }

    private bool TryReattachProxyAtLanding(NavMeshHit hit)
    {
        float heightTolerance = agentProxyGroundCheckDistance + characterController.skinWidth * 2f;
        bool wasDetached = IsProxyDetached;
        if (agent.isOnNavMesh)
            agent.nextPosition = hit.position;

        // nextPosition cannot cross disconnected polygons. Once the character
        // has landed on clear NavMesh, rebind the proxy there instead of leaving
        // it at the old edge. Preserve the CharacterController's physical pose.
        bool rebound = false;
        if (!IsProxyAtLanding(hit.position, heightTolerance))
        {
            Vector3 characterPosition = transform.position;
            bool warped = agent.Warp(hit.position);
            transform.position = characterPosition;
            if (!warped || !IsProxyAtLanding(hit.position, heightTolerance))
                return false;

            rebound = true;
        }

        if (wasDetached || rebound || agent.isStopped)
        {
            if (!agent.isOnOffMeshLink)
                agent.ResetPath();
            agent.velocity = Vector3.zero;
            characterPathValid = false;
            navigationOriginFrame = -1;
            repathTimer = 0f;
        }

        agent.isStopped = false;
        return true;
    }

    private bool TrySampleLandingPosition(Vector3 feetPosition, float sampleRadius, out NavMeshHit hit)
    {
        float landingRadius = Mathf.Min(sampleRadius, Mathf.Max(0.1f, agent.radius));
        float heightTolerance = agentProxyGroundCheckDistance + characterController.skinWidth * 2f;
        return TrySampleSafeProxyPosition(feetPosition, landingRadius, out hit) &&
            Mathf.Abs(hit.position.y - feetPosition.y) <= heightTolerance;
    }

    private bool IsProxyAtLanding(Vector3 landingPosition, float heightTolerance)
    {
        if (!agent.isOnNavMesh)
            return false;

        Vector3 delta = agent.nextPosition - landingPosition;
        // The agent's configured base offset is not a failure to reconnect.
        if (Mathf.Abs(delta.y) > Mathf.Abs(agent.baseOffset) + heightTolerance)
            return false;

        delta.y = 0f;
        float horizontalTolerance = Mathf.Max(0.05f, characterController.skinWidth);
        return delta.sqrMagnitude <= horizontalTolerance * horizontalTolerance;
    }

    private void UpdateParkourSurfaceExit(Vector3 feetPosition, RaycastHit support)
    {
        if (IsExitingParkourSurface || Time.time < nextSurfaceConnectionCheckTime ||
            (!hasDestination && parkourTravelDirection.sqrMagnitude <= 0.001f))
            return;

        nextSurfaceConnectionCheckTime = Time.time + Mathf.Max(0.05f, repathInterval);
        if (feetPosition.y <= agent.nextPosition.y + agentProxyGroundCheckDistance)
            return;

        var filter = new NavMeshQueryFilter
        {
            agentTypeID = agent.agentTypeID,
            areaMask = agent.areaMask
        };
        bool hasTopNavMesh = TrySampleSupportedNavMesh(
            feetPosition, support, agentProxySampleRadius, out NavMeshHit topHit);

        // Allocate on the main thread, never in a MonoBehaviour field initializer.
        surfaceConnectionPath ??= new NavMeshPath();
        bool connectedToGround = hasTopNavMesh && NavMesh.CalculatePath(
            topHit.position, agent.nextPosition, filter, surfaceConnectionPath) &&
            surfaceConnectionPath.status == NavMeshPathStatus.PathComplete;

        if (!connectedToGround)
            SetParkourSurfaceExit(true);
    }

    private void SetParkourSurfaceExit(bool exiting, Vector3? landing = null)
    {
        if (IsExitingParkourSurface == exiting)
            return;

        IsExitingParkourSurface = exiting;
        characterPathValid = false;
        repathTimer = 0f;
        navigationOriginFrame = -1;
        surfaceExitElapsed = 0f;
        surfaceExitLanding = landing;
        surfaceExitProgressOrigin = transform.position;
        nextSurfaceExitDirection = 0;

        if (exiting && parkourTravelDirection.sqrMagnitude <= 0.001f)
        {
            parkourTravelDirection = transform.forward;
            parkourTravelDirection.y = 0f;
            parkourTravelDirection.Normalize();
        }

        if (exiting)
        {
            surfaceExitInitialDirection = parkourTravelDirection;
            EndParkourAlignment();
            ContinueParkourTravel();
        }
    }

    private bool TryFindSafeProxyPosition(
        Vector3 sampleOrigin,
        float sampleRadius,
        out NavMeshHit safeHit)
    {
        if (TrySampleSafeProxyPosition(sampleOrigin, sampleRadius, out safeHit))
            return true;

        Vector3 forward = movementIntent != null
            ? movementIntent.MovementDirection
            : transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude <= 0.001f)
            forward = transform.forward;
        forward.Normalize();

        Vector3 right = Vector3.Cross(Vector3.up, forward).normalized;
        float offset = Mathf.Clamp(sampleRadius * 0.5f, 0.5f, 1.25f);
        float localSampleRadius = Mathf.Max(0.5f, offset * 0.5f);

        if (TrySampleSafeProxyPosition(
                sampleOrigin + forward * offset,
                localSampleRadius,
                out safeHit) ||
            TrySampleSafeProxyPosition(
                sampleOrigin - forward * offset,
                localSampleRadius,
                out safeHit) ||
            TrySampleSafeProxyPosition(
                sampleOrigin + right * offset,
                localSampleRadius,
                out safeHit) ||
            TrySampleSafeProxyPosition(
                sampleOrigin - right * offset,
                localSampleRadius,
                out safeHit))
        {
            return true;
        }

        safeHit = default;
        return false;
    }

    private bool TrySampleSafeProxyPosition(
        Vector3 sampleOrigin,
        float sampleRadius,
        out NavMeshHit hit)
    {
        var filter = new NavMeshQueryFilter
        {
            agentTypeID = agent.agentTypeID,
            areaMask = agent.areaMask
        };
        if (!NavMesh.SamplePosition(
                sampleOrigin,
                out hit,
                sampleRadius,
                filter))
        {
            return false;
        }

        return IsAgentProxyCapsuleClear(hit.position);
    }

    private bool IsAgentProxyCapsuleClear(Vector3 position)
    {
        float proxyRadius = Mathf.Max(0.05f, agent.radius * 0.9f);
        float proxyHeight = Mathf.Max(proxyRadius * 2f, agent.height * 0.9f);
        Vector3 capsuleBottom = position + Vector3.up * proxyRadius;
        Vector3 capsuleTop = position + Vector3.up * (proxyHeight - proxyRadius);

        return !Physics.CheckCapsule(
                capsuleBottom,
                capsuleTop,
                proxyRadius,
                agentProxyObstacleLayer,
                QueryTriggerInteraction.Ignore);
    }

    private void StopNavigationIntent()
    {
        if (movementIntent != null)
            movementIntent.StopMovement();

        if (parkourDetector != null)
            parkourDetector.ClearObstacleDetectionDirection();
    }
}
