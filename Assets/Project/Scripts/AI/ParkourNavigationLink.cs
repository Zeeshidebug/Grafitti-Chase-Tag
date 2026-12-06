using System.Collections.Generic;
using Unity.AI.Navigation;
using UnityEngine;

[DisallowMultipleComponent]
[RequireComponent(typeof(NavMeshLink))]
public sealed class ParkourNavigationLink : MonoBehaviour
{
    internal static readonly List<ParkourNavigationLink> ActiveLinks = new();
    public const int NavigationArea = 2; // Built-in Jump area.

    public enum Crossing
    {
        Vault,
        Drop
    }

    [SerializeField] private Crossing action;
    [SerializeField] private Collider obstacle;
    [SerializeField, Min(0.1f)] private float landingTolerance = 1.25f;
    [SerializeField, Min(0.5f)] private float maximumDropHeight = 5f;

    public Crossing Action => action;
    public Collider Obstacle => obstacle;
    public float LandingTolerance => landingTolerance;
    public float MaximumDropHeight => maximumDropHeight;
    internal NavMeshLink NativeLink { get; private set; }

    private void OnEnable()
    {
        NativeLink = GetComponent<NavMeshLink>();
        ActiveLinks.Add(this);
    }

    private void OnDisable() => ActiveLinks.Remove(this);

    internal void GetEndpoints(out Vector3 start, out Vector3 end)
    {
        start = NativeLink.startTransform != null
            ? NativeLink.startTransform.position
            : transform.position + transform.rotation * NativeLink.startPoint;
        end = NativeLink.endTransform != null
            ? NativeLink.endTransform.position
            : transform.position + transform.rotation * NativeLink.endPoint;
    }
}
