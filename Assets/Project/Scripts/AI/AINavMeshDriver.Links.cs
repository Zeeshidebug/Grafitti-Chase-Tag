using Unity.AI.Navigation;
using UnityEngine;
using UnityEngine.AI;

public partial class AINavMeshDriver
{
    private ParkourNavigationLink activeParkourLink;
    private Vector3 linkTakeoff;
    private Vector3 linkLanding;
    private float linkElapsed;
    private float parkourAreaBlockedUntil;
    private bool linkMoving;
    private bool linkLeftGround;

    public bool IsUsingParkourLink => activeParkourLink != null;
    public ParkourNavigationLink ReadyParkourLink { get; private set; }
    public Vector3 ParkourLinkLanding => linkLanding;
    public Vector3 ParkourLinkDirection => HorizontalDirection(linkLanding - linkTakeoff);

    public bool CanStartLocalParkour()
    {
        if (!hasDestination || agent == null || !agent.enabled ||
            TryGetPlannedParkourLink(characterController.radius + 3f, out _, out _, out _))
            return false;

        return IsWaitingForTraversal || (!IsProxyDetached && agent.isOnNavMesh && !agent.pathPending && agent.hasPath) ||
            (IsProxyDetached && characterPathValid && characterPath.status == NavMeshPathStatus.PathPartial);
    }

    private Vector3 CharacterFeet => transform.position +
        CharacterControllerGeometry.GetWorldBottomOffset(characterController);

    private bool UpdateParkourLink()
    {
        if (activeParkourLink == null && !TryApproachParkourLink())
            return false;

        ReadyParkourLink = null;
        if (isParkourTraversalActive)
        {
            DebugNavigationStatus = "Traversing linked Vault";
            if (parkourRecoveryPending && IsCharacterGrounded())
                FinishParkourLink();
            return true;
        }

        Vector3 feet = CharacterFeet;
        if (!linkMoving && (!activeParkourLink.isActiveAndEnabled ||
            !activeParkourLink.NativeLink.isActiveAndEnabled || !activeParkourLink.NativeLink.activated))
        {
            FailParkourLink();
            return true;
        }

        linkElapsed += Time.deltaTime;
        if (linkElapsed > (linkMoving ? 5f : 2.5f))
        {
            if (IsCharacterGrounded())
                FailParkourLink();
            else
                StopNavigationIntent();
            return true;
        }

        if (linkMoving)
        {
            linkLeftGround |= !IsCharacterGrounded();
            if (IsCharacterGrounded() && linkLeftGround && IsNearLinkLanding(feet))
                FinishParkourLink();
            else
                SteerOnParkourLink(linkLanding - feet, ParkourLinkDirection, 0.55f);
            return true;
        }

        Vector3 toTakeoff = linkTakeoff - feet;
        if (HorizontalDistance(feet, linkTakeoff) > Mathf.Max(0.2f, characterController.radius * 0.45f))
        {
            SteerOnParkourLink(toTakeoff, HorizontalDirection(toTakeoff), 0.35f);
            DebugNavigationStatus = "Approaching parkour link";
            return true;
        }

        if (!IsCharacterGrounded())
            return true;

        if (activeParkourLink.Action == ParkourNavigationLink.Crossing.Vault)
        {
            SteerOnParkourLink(Vector3.zero, ParkourLinkDirection, 0.35f);
            ReadyParkourLink = activeParkourLink;
            DebugNavigationStatus = "Preparing linked Vault";
            return true;
        }

        if (!CanDropAlongLink(feet))
        {
            FailParkourLink();
            return true;
        }

        linkMoving = true;
        linkElapsed = 0f;
        SteerOnParkourLink(linkLanding - feet, ParkourLinkDirection, 0.55f);
        DebugNavigationStatus = "Traversing linked Drop";
        return true;
    }

    private bool TryApproachParkourLink()
    {
        if (!hasDestination || isParkourTraversalActive || !IsCharacterGrounded() ||
            agent == null || !agent.enabled ||
            !TryGetPlannedParkourLink(Mathf.Max(1.35f, characterController.radius * 2.25f),
                out ParkourNavigationLink crossing, out Vector3 start, out Vector3 end))
            return false;

        Vector3 feet = CharacterFeet;
        activeParkourLink = crossing;
        linkTakeoff = start;
        linkLanding = end;
        linkElapsed = 0f;
        if (!TryGetGroundSupport(feet, out RaycastHit support) || !CanWalkAcrossSurface(feet, support, linkTakeoff))
        {
            if (agent.isOnNavMesh && agent.isOnOffMeshLink)
            {
                FailParkourLink();
                return true;
            }
            activeParkourLink = null;
            return false;
        }

        EndParkourAlignment();
        if (agent.isOnNavMesh)
        {
            agent.isStopped = true;
            agent.velocity = Vector3.zero;
        }
        return true;
    }

    private bool TryGetPlannedParkourLink(float approachDistance, out ParkourNavigationLink crossing,
        out Vector3 start, out Vector3 end)
    {
        crossing = null;
        start = end = default;
        Vector3 feet = CharacterFeet;
        float allowedHeight = SurfaceReentryHeightTolerance + 0.25f;
        if (!IsProxyDetached && agent.isOnNavMesh)
        {
            OffMeshLinkData data = agent.isOnOffMeshLink ? agent.currentOffMeshLinkData : agent.nextOffMeshLinkData;
            if (!data.valid || data.owner is not NavMeshLink native ||
                !native.TryGetComponent(out crossing) || !crossing.isActiveAndEnabled)
                return false;

            start = data.startPos;
            end = data.endPos;
            return HorizontalDistance(feet, start) <= approachDistance && Mathf.Abs(feet.y - start.y) <= allowedHeight;
        }

        // The detached capsule uses a static NavMeshPath, which has no link owner API.
        // Recognize the same authored point-to-point crossing in the path's next segment.
        if (!characterPathValid || characterPathCornerCount < 2 || characterPath.status != NavMeshPathStatus.PathComplete)
            return false;

        int first = Mathf.Max(0, characterPathCornerIndex - 1);
        int last = Mathf.Min(characterPathCornerCount - 2, characterPathCornerIndex);
        foreach (ParkourNavigationLink candidate in ParkourNavigationLink.ActiveLinks)
        {
            NavMeshLink native = candidate.NativeLink;
            if (!native.isActiveAndEnabled || !native.activated || native.width > 0.01f ||
                native.agentTypeID != agent.agentTypeID || (agent.areaMask & (1 << native.area)) == 0)
                continue;

            candidate.GetEndpoints(out Vector3 from, out Vector3 to);
            for (int index = first; index <= last; index++)
            {
                Vector3 before = characterPathCorners[index];
                Vector3 after = characterPathCorners[index + 1];
                if (HorizontalDistance(feet, before) > approachDistance || Mathf.Abs(feet.y - before.y) > allowedHeight)
                    continue;
                if (!MatchesLinkSegment(before, after, from, to) &&
                    !(native.bidirectional && MatchesLinkSegment(before, after, to, from)))
                    continue;

                crossing = candidate;
                start = before;
                end = after;
                return true;
            }
        }

        return false;
    }

    private static bool MatchesLinkSegment(Vector3 before, Vector3 after, Vector3 start, Vector3 end) =>
        (before - start).sqrMagnitude <= 0.2f && (after - end).sqrMagnitude <= 0.2f;

    private void SteerOnParkourLink(Vector3 travel, Vector3 facing, float brakingDistance)
    {
        travel.y = 0f;
        movementIntent.SetMovementIntent(travel.normalized * Mathf.Clamp01(travel.magnitude / brakingDistance), facing);
        if (parkourDetector != null)
            parkourDetector.SetObstacleDetectionDirection(facing);
    }

    private bool CanDropAlongLink(Vector3 feet)
    {
        if (!Physics.Raycast(linkLanding + Vector3.up * 0.45f, Vector3.down, out RaycastHit landing,
                0.9f, GroundProbeMask, QueryTriggerInteraction.Ignore) ||
            landing.normal.y < MinimumGroundNormal ||
            !TrySampleLandingPosition(landing.point, 0.4f, out _))
            return false;

        float drop = feet.y - landing.point.y;
        if (drop <= agentProxyGroundCheckDistance || drop > activeParkourLink.MaximumDropHeight)
            return false;

        Vector3 offset = linkLanding - feet;
        offset.y = 0f;
        CharacterControllerGeometry.GetCapsulePoints(characterController,
            transform.TransformPoint(characterController.center), out Vector3 top,
            out Vector3 bottom, out float radius);
        float queryRadius = Mathf.Max(0.05f, radius - characterController.skinWidth);
        return !Physics.CapsuleCast(top, bottom, queryRadius, offset.normalized, offset.magnitude, GroundProbeMask,
                   QueryTriggerInteraction.Ignore) &&
               !Physics.CapsuleCast(top + offset, bottom + offset, queryRadius, Vector3.down,
                   Mathf.Max(0f, drop - characterController.skinWidth), GroundProbeMask, QueryTriggerInteraction.Ignore);
    }

    private bool IsNearLinkLanding(Vector3 point) =>
        HorizontalDistance(point, linkLanding) <= activeParkourLink.LandingTolerance &&
        Mathf.Abs(point.y - linkLanding.y) <= SurfaceReentryHeightTolerance + 0.25f;

    private bool FinishParkourLink()
    {
        Vector3 feet = CharacterFeet;
        if (!IsNearLinkLanding(feet) || !TryGetGroundSupport(feet, out RaycastHit support) ||
            !TrySampleSupportedNavMesh(feet, support, Mathf.Max(0.15f, agent.radius), out NavMeshHit hit) ||
            !IsNearLinkLanding(hit.position))
        {
            FailParkourLink();
            return false;
        }

        if (agent.isOnOffMeshLink && agent.currentOffMeshLinkData.owner is NavMeshLink nativeLink &&
            nativeLink.GetComponent<ParkourNavigationLink>() == activeParkourLink)
            agent.CompleteOffMeshLink();

        ReleaseParkourLink();
        bool synced = TryReattachProxyAtLanding(hit);
        proxySyncFailed = !synced;
        IsOnParkourSurface = false;
        attachedObstacleSupport = synced && (agentProxyObstacleLayer.value & (1 << support.collider.gameObject.layer)) != 0
            ? support.collider : null;
        SetParkourSurfaceExit(false);
        StopNavigationIntent();
        repathTimer = 0f;
        DebugNavigationStatus = "Landed from parkour link";
        return synced;
    }

    private void FailParkourLink()
    {
        CancelParkourLink();
        if ((agent.areaMask & (1 << ParkourNavigationLink.NavigationArea)) != 0)
        {
            agent.areaMask &= ~(1 << ParkourNavigationLink.NavigationArea);
            parkourAreaBlockedUntil = Time.time + 2f;
        }

        repathTimer = 0f;
        StopNavigationIntent();
        DebugNavigationStatus = "Parkour link rejected; replanning";
    }

    private void CancelParkourLink()
    {
        if (activeParkourLink == null)
            return;

        ReleaseParkourLink();
        if (agent == null || !agent.enabled || !agent.isOnNavMesh)
            return;

        if (agent.isOnOffMeshLink)
        {
            Vector3 feet = CharacterFeet;
            if (!TryGetGroundSupport(feet, out RaycastHit support) ||
                !TrySampleSupportedNavMesh(feet, support, Mathf.Max(0.15f, agent.radius), out NavMeshHit hit))
                return;

            // ResetPath completes a native link immediately. First place the
            // proxy on the character's verified side and preserve the pose.
            Vector3 position = transform.position;
            agent.Warp(hit.position);
            transform.position = position;
        }

        if (agent.isOnNavMesh && !agent.isOnOffMeshLink)
        {
            agent.ResetPath();
            agent.isStopped = false;
        }
    }

    private void ReleaseParkourLink()
    {
        activeParkourLink = null;
        ReadyParkourLink = null;
        linkMoving = false;
        linkLeftGround = false;
        parkourRecoveryPending = false;
        isParkourTraversalActive = false;
        navigationOriginFrame = -1;
    }

    private void RefreshParkourLinkArea()
    {
        if (parkourAreaBlockedUntil > 0f && Time.time >= parkourAreaBlockedUntil)
            RestoreParkourLinkArea();
    }

    private void RestoreParkourLinkArea()
    {
        if (parkourAreaBlockedUntil <= 0f || agent == null)
            return;

        parkourAreaBlockedUntil = 0f;
        agent.areaMask |= 1 << ParkourNavigationLink.NavigationArea;
        repathTimer = 0f;
    }

    private static Vector3 HorizontalDirection(Vector3 direction)
    {
        direction.y = 0f;
        return direction.normalized;
    }
}
