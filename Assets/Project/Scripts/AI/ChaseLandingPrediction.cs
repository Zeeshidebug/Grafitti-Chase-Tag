using UnityEngine;

public static class ChaseLandingPrediction
{
    private const float MaxPredictionTime = 0.8f;
    private const float MaxHorizontalTravel = 5.5f;
    private const int SegmentCount = 8;

    public static bool TryFindLanding(CharacterController capsule, Vector3 feet,
        Vector3 measuredVelocity, float gravity, LayerMask worldMask, out RaycastHit landing)
    {
        landing = default;
        if (capsule == null || gravity >= 0f)
            return false;

        float horizontalSpeed = new Vector2(measuredVelocity.x, measuredVelocity.z).magnitude;
        float duration = Mathf.Min(MaxPredictionTime, MaxHorizontalTravel / Mathf.Max(0.01f, horizontalSpeed));
        if (measuredVelocity.y + gravity * duration >= 0f)
            return false;

        CharacterControllerGeometry.GetCapsulePoints(capsule, Vector3.zero,
            out Vector3 localTop, out Vector3 localBottom, out float localRadius);
        Vector3 scale = capsule.transform.lossyScale;
        float horizontalScale = Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));
        float radius = localRadius * horizontalScale;
        if (radius <= 0f)
            return false;

        float height = Mathf.Max(radius * 2f, (localTop.y - localBottom.y + localRadius * 2f) * Mathf.Abs(scale.y));
        Vector3 bottom = feet + Vector3.up * radius;
        Vector3 top = feet + Vector3.up * (height - radius);
        float inset = Mathf.Min(radius * 0.25f, Mathf.Max(0.01f, capsule.skinWidth * horizontalScale));
        float castRadius = radius - inset;
        // The inset allows ordinary skin contact at takeoff. A cast starting inside
        // solid geometry can miss that geometry, so treat deeper overlap as uncertain.
        if (Physics.CheckCapsule(top, bottom, castRadius, worldMask, QueryTriggerInteraction.Ignore))
            return false;

        float minNormalY = Mathf.Max(0.01f, Mathf.Cos(capsule.slopeLimit * Mathf.Deg2Rad));
        float stepTime = duration / SegmentCount;
        Vector3 previous = Vector3.zero;
        for (int i = 1; i <= SegmentCount; i++)
        {
            float t = i * stepTime;
            Vector3 offset = measuredVelocity * t + Vector3.up * (0.5f * gravity * t * t);
            Vector3 segment = offset - previous;
            float distance = segment.magnitude;
            if (distance > 0.0001f && Physics.CapsuleCast(top + previous, bottom + previous, castRadius,
                    segment / distance, out RaycastHit contact, distance, worldMask, QueryTriggerInteraction.Ignore))
            {
                float fraction = contact.distance / distance;
                float contactTime = (i - 1 + fraction) * stepTime;
                if (contact.distance <= 0f || measuredVelocity.y + gravity * contactTime >= 0f ||
                    contact.normal.y < minNormalY)
                    return false;

                // A grazing edge can yield an upward capsule-cast normal. Confirm a
                // walkable face beneath the projected feet, at the contacted floor.
                Vector3 center = feet + previous + segment * fraction;
                float surfaceY = contact.point.y - ((center.x - contact.point.x) * contact.normal.x +
                    (center.z - contact.point.z) * contact.normal.z) / contact.normal.y;
                float probe = Mathf.Max(0.05f, inset * 2f);
                Vector3 origin = new Vector3(center.x, surfaceY + probe, center.z);
                if (!Physics.Raycast(origin, Vector3.down, out RaycastHit support, probe * 2f,
                        worldMask, QueryTriggerInteraction.Ignore) || support.normal.y < minNormalY ||
                    support.collider != contact.collider)
                    return false;

                landing = support;
                return true;
            }
            previous = offset;
        }

        return false;
    }
}
