using System.Collections;
using UnityEngine;

public class BuffNerfToken : MonoBehaviour
{
    [SerializeField] private BuffNerfEffect effect;
    [SerializeField] private Transform presentationRoot;

    private static readonly int SpawnState = Animator.StringToHash("Base Layer.Spawn");
    private static readonly int DespawnState = Animator.StringToHash("Base Layer.Despawn");
    private Collider[] tokenColliders = System.Array.Empty<Collider>();
    private Animator animator;
    private BuffNerfSpawner spawner;
    private Coroutine presentation;
    private Vector3 restScale;
    private bool retired;

    public BuffNerfEffect EffectData => effect;
    public StatType StatType => effect.statType;
    public bool IsAvailable => !retired && effect != null && isActiveAndEnabled;

    private void Awake()
    {
        tokenColliders = GetComponentsInChildren<Collider>(true);
        animator = presentationRoot != null
            ? presentationRoot.GetComponentInChildren<Animator>(true)
            : GetComponentInChildren<Animator>(true);

        if (presentationRoot == null && animator != null && animator.transform != transform)
            presentationRoot = animator.transform;

        // A legacy token may put its trigger on a visible object. Never
        // animate that transform procedurally or its pickup shape would move.
        foreach (Collider tokenCollider in tokenColliders)
        {
            if (presentationRoot != null && tokenCollider.transform.IsChildOf(presentationRoot))
                presentationRoot = null;
            if (animator != null && tokenCollider.transform.IsChildOf(animator.transform))
                animator = null;
        }

        if (presentationRoot != null)
            restScale = presentationRoot.localScale;
    }

    private void Start()
    {
        if (retired || PlayState(SpawnState) || presentationRoot == null) return;
        presentation = StartCoroutine(ScalePresentation(0f, 1f, 0.25f));
    }

    internal void BindSpawner(BuffNerfSpawner owner) => spawner = owner;

    private void OnTriggerEnter(Collider other)
    {
        if (!IsAvailable || GameplayPauseController.IsPaused) return;

        RoleController role = other.GetComponentInParent<RoleController>();
        BuffNerfController controller = other.GetComponentInParent<BuffNerfController>();
        if (role == null || controller == null || !controller.isActiveAndEnabled) return;

        bool sprayStat = effect.statType == StatType.TagSprayRange || effect.statType == StatType.TagSprayRadius;
        bool denied = role.IsEvader && sprayStat;
        BeginDespawn();

        if (!denied)
            controller.ApplyEffect(effect);

        AudioManager.Cue cue = denied ? AudioManager.Cue.TokenDestroyed
            : effect.effectType == EffectType.Buff ? AudioManager.Cue.BuffTokenPickup
            : AudioManager.Cue.NerfTokenPickup;
        // The pickup can outlast its visual (especially with a delayed cue).
        // The spawner owns audio for the whole round.
        Behaviour audioOwner = spawner != null ? spawner : controller;
        AudioManager.PlayWorld(cue, audioOwner, transform.position);
    }

    internal void BeginDespawn()
    {
        if (retired) return;
        Retire();
        if (presentation != null) StopCoroutine(presentation);
        StopAuxiliaryEffects();

        if (PlayState(DespawnState))
            presentation = StartCoroutine(WaitForDespawn());
        else if (presentationRoot != null)
            presentation = StartCoroutine(ScalePresentation(presentationRoot.localScale.magnitude /
                Mathf.Max(restScale.magnitude, 0.001f), 0f, 0.24f));
        else
            Destroy(gameObject);
    }

    internal void RemoveImmediately()
    {
        Retire();
        Destroy(gameObject);
    }

    private void Retire()
    {
        retired = true;
        foreach (Collider tokenCollider in tokenColliders)
        {
            if (tokenCollider != null)
                tokenCollider.enabled = false;
        }
    }

    private bool PlayState(int state)
    {
        if (animator == null || !animator.isActiveAndEnabled || animator.runtimeAnimatorController == null ||
            !animator.HasState(0, state))
            return false;

        animator.Play(state, 0, 0f);
        return true;
    }

    private IEnumerator WaitForDespawn()
    {
        // Allow the Animator to evaluate the request before reading its state.
        float elapsed = 0f;
        while (elapsed < 3f)
        {
            yield return null;
            elapsed += Time.deltaTime;
            if (animator == null || !animator.isActiveAndEnabled) break;
            var state = animator.GetCurrentAnimatorStateInfo(0);
            if (state.fullPathHash == DespawnState && state.normalizedTime >= 1f) break;
        }
        Destroy(gameObject);
    }

    private IEnumerator ScalePresentation(float startScale, float endScale, float duration)
    {
        float elapsed = 0f;
        while (elapsed < duration)
        {
            float scale = Mathf.SmoothStep(startScale, endScale, elapsed / duration);
            presentationRoot.localScale = restScale * scale;
            yield return null;
            elapsed += Time.deltaTime;
        }
        presentationRoot.localScale = restScale * endScale;
        presentation = null;
        if (retired) Destroy(gameObject);
    }

    private void StopAuxiliaryEffects()
    {
        foreach (var particles in GetComponentsInChildren<ParticleSystem>())
            particles.Stop(false, ParticleSystemStopBehavior.StopEmitting);
        foreach (Light tokenLight in GetComponentsInChildren<Light>())
            tokenLight.enabled = false;
        if (presentationRoot == null) return;
        foreach (Renderer renderer in GetComponentsInChildren<Renderer>())
        {
            if (!(renderer is ParticleSystemRenderer) && !renderer.transform.IsChildOf(presentationRoot))
                renderer.enabled = false;
        }
    }
}
