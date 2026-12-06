using UnityEngine;
using UnityEngine.AI;

public partial class UtilityAIController
{
    private const float ChaseSurfaceHeightTolerance = 0.45f;
    private const float ChaseSupportSeamTolerance = 0.2f;
    private const float ChaseProjectionDepth = 32f;
    private const float ChaseWaypointMemory = 2f;
    private const float AirborneChaseDecisionInterval = 0.2f;

    private enum ChaseWaypointSource { Ground, Landing, Held, Below, Edge }

    private struct ChaseWaypoint
    {
        public Vector3 Position;
        public float PathLength;
        public bool IsComplete;
        public ChaseWaypointSource Source;
    }

    private Transform observedChasePlayer;
    private CharacterController chasePlayerCapsule;
    private CharacterMovement chasePlayerMovement;
    private CharacterState chasePlayerState;
    private Vector3 chasePlayerFeet;
    private Vector3 chasePlayerVelocity;
    private bool hasChaseObservation;
    private bool chasePlayerGrounded;
    private Vector3 lastChaseWaypoint;
    private float lastChaseWaypointUntil;

    private void ResetChaseObservation()
    {
        hasChaseObservation = false;
        chasePlayerGrounded = false;
        chasePlayerVelocity = Vector3.zero;
        lastChaseWaypointUntil = 0f;
    }

    private void ObserveChaseTarget()
    {
        if (observedChasePlayer != player)
        {
            ResetChaseObservation();
            observedChasePlayer = player;
            chasePlayerCapsule = player != null ? player.GetComponentInParent<CharacterController>() : null;
            chasePlayerMovement = player != null ? player.GetComponentInParent<CharacterMovement>() : null;
            chasePlayerState = player != null ? player.GetComponentInParent<CharacterState>() : null;
        }

        if (player == null)
            return;

        Vector3 feet = chasePlayerCapsule != null
            ? chasePlayerCapsule.transform.position + CharacterControllerGeometry.GetWorldBottomOffset(chasePlayerCapsule)
            : player.position;
        Vector3 displacement = feet - chasePlayerFeet;
        LocomotionState state = chasePlayerState != null ? chasePlayerState.CurrentState : LocomotionState.Grounded;
        bool grounded = (chasePlayerCapsule == null || chasePlayerCapsule.isGrounded) &&
            (state == LocomotionState.Grounded || state == LocomotionState.Sliding);
        bool teleported = hasChaseObservation && displacement.sqrMagnitude > 36f;
        if (teleported)
            lastChaseWaypointUntil = 0f;

        if (!hasChaseObservation || grounded != chasePlayerGrounded || teleported)
            decisionTimer = 0f;

        chasePlayerVelocity = hasChaseObservation && !teleported && Time.deltaTime > 0f
            ? displacement / Time.deltaTime : Vector3.zero;
        chasePlayerFeet = feet;
        chasePlayerGrounded = grounded;
        hasChaseObservation = true;
    }

    private void ChooseChaseDestination()
    {
        if (player == null)
        {
            ClearCurrentDestination(resetRecovery: false);
            DebugSelectedDecision = "Chase (player unavailable)";
            return;
        }

        float playerDistance = Vector3.Distance(transform.position, player.position);
        float score = EvaluateChaserDistance(playerDistance);
        DebugPlayerDistance = playerDistance;
        DebugChaseScore = score;

        if (!TryChooseChaseWaypoint(out ChaseWaypoint waypoint))
        {
            if (KeepDestinationForProxySearch())
                return;

            ClearCurrentDestination(resetRecovery: false);
            DebugDestination = Vector3.zero;
            DebugSelectedDecision = "Chase (waiting for NavMesh)";
            return;
        }

        bool directlyTracked = waypoint.Source == ChaseWaypointSource.Ground || waypoint.Source == ChaseWaypointSource.Landing;
        if (directlyTracked)
        {
            lastChaseWaypoint = waypoint.Position;
            lastChaseWaypointUntil = Time.time + Mathf.Max(ChaseWaypointMemory, decisionInterval * 3f);
            if (TryUseTokenDestination(waypoint.Position, waypoint.PathLength, score,
                    Vector3.Distance(waypoint.Position, player.position)))
                return;
        }

        bool approach = waypoint.Source == ChaseWaypointSource.Edge ||
            (chasePlayerGrounded && waypoint.Source == ChaseWaypointSource.Below);
        navMeshDriver.SetChaseDestination(waypoint.Position, chasePlayerFeet, approach);
        DebugSelectedDecision = waypoint.Source switch
        {
            ChaseWaypointSource.Ground => waypoint.IsComplete ? "Chase" : "Chase (partial: approach traversal)",
            ChaseWaypointSource.Landing => "Chase (predicted landing)",
            ChaseWaypointSource.Held => "Chase (last waypoint)",
            ChaseWaypointSource.Below => "Chase (projected ground)",
            _ => "Chase (reachable approach)"
        };
        DebugSelectedScore = score;
        DebugSelectedDistance = playerDistance;
        DebugSelectedPathLength = waypoint.PathLength;
        DebugSelectedPathQuality = waypoint.IsComplete ? 1f : 0f;
        DebugDestination = waypoint.Position;
    }

    private bool TryChooseChaseWaypoint(out ChaseWaypoint waypoint)
    {
        var filter = new NavMeshQueryFilter { agentTypeID = navMeshAgent.agentTypeID, areaMask = navMeshAgent.areaMask };
        int worldMask = Physics.DefaultRaycastLayers;
        if (chasePlayerCapsule != null)
            worldMask &= ~(1 << chasePlayerCapsule.gameObject.layer);

        RaycastHit support = default;
        bool hasSupport = chasePlayerGrounded && TryGetChaseSupport(worldMask, out support);
        if (hasSupport && TryChaseSurface(support, ChaseWaypointSource.Ground, filter, worldMask, out waypoint))
            return true;

        if (!chasePlayerGrounded && chasePlayerState != null && chasePlayerState.CurrentState == LocomotionState.Airborne &&
            chasePlayerMovement != null && chasePlayerCapsule != null)
        {
            Vector3 velocity = chasePlayerVelocity;
            velocity.y = chasePlayerMovement.VerticalVelocity;
            if (ChaseLandingPrediction.TryFindLanding(chasePlayerCapsule, chasePlayerFeet, velocity,
                    chasePlayerMovement.Gravity, worldMask, out RaycastHit landing) &&
                TryChaseSurface(landing, ChaseWaypointSource.Landing, filter, worldMask, out waypoint))
                return true;
        }

        if (!chasePlayerGrounded && Time.time < lastChaseWaypointUntil &&
            NavMesh.SamplePosition(lastChaseWaypoint, out NavMeshHit retained, 0.2f, filter) &&
            TryEvaluateChaseWaypoint(retained.position, ChaseWaypointSource.Held, out waypoint) &&
            waypoint.IsComplete)
            return true;

        Vector3 projectionStart = chasePlayerFeet;
        if (hasSupport)
            projectionStart.y = support.point.y - 0.1f;
        if (Physics.Raycast(projectionStart, Vector3.down, out RaycastHit ground, ChaseProjectionDepth,
                worldMask, QueryTriggerInteraction.Ignore) &&
            IsWalkableChaseSupport(ground) &&
            TryChaseSurface(ground, ChaseWaypointSource.Below, filter, worldMask, out waypoint))
            return true;

        // Fall back to the edge of the region the AI can physically approach.
        // The driver still faces the actual player when it reaches this point.
        if (navMeshDriver.TryGetNavigationOrigin(out Vector3 origin))
        {
            if (!navMeshDriver.IsProxyDetached)
                origin.y -= navMeshAgent.baseOffset;
            if (NavMesh.SamplePosition(origin, out NavMeshHit from, 0.5f, filter))
            {
                Vector3 towardPlayer = new(chasePlayerFeet.x, from.position.y, chasePlayerFeet.z);
                Vector3 approach = NavMesh.Raycast(from.position, towardPlayer, out NavMeshHit edge, filter)
                    ? edge.position : towardPlayer;
                if (NavMesh.SamplePosition(approach, out NavMeshHit reachable, 0.3f, filter) &&
                    TryEvaluateChaseWaypoint(reachable.position, ChaseWaypointSource.Edge, out waypoint))
                    return true;
            }
        }

        waypoint = default;
        return false;
    }

    private bool TryGetChaseSupport(int worldMask, out RaycastHit support)
    {
        Vector3 aboveFeet = chasePlayerFeet + Vector3.up * ChaseSurfaceHeightTolerance;
        float radius = chasePlayerCapsule != null ? chasePlayerCapsule.radius * 0.65f : 0f;
        int directions = radius > 0f ? 8 : 0;
        for (int i = 0; i <= directions; i++)
        {
            Vector3 offset = i == 0 ? Vector3.zero :
                Quaternion.AngleAxis((i - 1) * 45f, Vector3.up) * Vector3.forward * radius;
            if (Physics.Raycast(aboveFeet + offset, Vector3.down, out support, ChaseSurfaceHeightTolerance * 2f,
                    worldMask, QueryTriggerInteraction.Ignore) && IsWalkableChaseSupport(support))
                return true;
        }
        support = default;
        return false;
    }

    private bool TryChaseSurface(RaycastHit support, ChaseWaypointSource source, NavMeshQueryFilter filter,
        int worldMask, out ChaseWaypoint waypoint)
    {
        float radius = destinationSampleRadius;
        for (int i = 0; i <= 8; i++)
        {
            Vector3 offset = i == 0 ? Vector3.zero :
                Quaternion.AngleAxis((i - 1) * 45f, Vector3.up) * Vector3.forward * (radius * 0.5f);
            Vector3 sample = support.point + offset;
            sample.y -= Vector3.Dot(support.normal, offset) / support.normal.y;
            if (!NavMesh.SamplePosition(sample, out NavMeshHit hit, i == 0 ? radius : radius * 0.5f, filter))
                continue;

            Vector3 delta = hit.position - support.point;
            float separationFromPlane = Mathf.Abs(Vector3.Dot(support.normal, delta));
            if (delta.x * delta.x + delta.z * delta.z > radius * radius ||
                separationFromPlane > ChaseSurfaceHeightTolerance)
                continue;

            // Check the baked point against collision geometry as well as the
            // original support plane, so a sample across a deck won't win.
            if (!Physics.Raycast(hit.position + Vector3.up * ChaseSurfaceHeightTolerance, Vector3.down,
                    out RaycastHit sampledSupport, ChaseSurfaceHeightTolerance * 2f, worldMask,
                    QueryTriggerInteraction.Ignore) || !IsWalkableChaseSupport(sampledSupport) ||
                (sampledSupport.collider != support.collider &&
                    Mathf.Abs(Vector3.Dot(support.normal, sampledSupport.point - support.point)) > ChaseSupportSeamTolerance))
                continue;

            if (TryEvaluateChaseWaypoint(hit.position, source, out waypoint) &&
                (source == ChaseWaypointSource.Ground || waypoint.IsComplete))
                return true;
        }

        waypoint = default;
        return false;
    }

    private bool IsWalkableChaseSupport(RaycastHit support)
    {
        float slope = chasePlayerCapsule != null ? chasePlayerCapsule.slopeLimit : 45f;
        return support.normal.y >= Mathf.Cos(Mathf.Min(89f, slope) * Mathf.Deg2Rad);
    }

    private bool TryEvaluateChaseWaypoint(Vector3 point, ChaseWaypointSource source, out ChaseWaypoint waypoint)
    {
        NavMeshPath path = EvaluationPath;
        if (!navMeshDriver.TryCalculateNavigationPath(point, path) || path.status == NavMeshPathStatus.PathInvalid)
        {
            waypoint = default;
            return false;
        }

        bool complete = path.status == NavMeshPathStatus.PathComplete;
        waypoint = new ChaseWaypoint
        {
            Position = point,
            Source = source,
            IsComplete = complete,
            PathLength = complete ? NavMeshPathUtility.CalculateLength(path, ref pathCorners) :
                Vector3.Distance(navMeshDriver.NavigationOrigin, point)
        };
        return true;
    }
}
