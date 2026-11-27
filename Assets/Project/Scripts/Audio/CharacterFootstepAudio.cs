using System.Collections.Generic;
using UnityEngine;

public sealed class CharacterFootstepAudio : MonoBehaviour
{
    private const float MinimumRepeatTime = 0.11f;
    private static readonly int Locomotion = Animator.StringToHash("Locomotion");
    private static readonly int StrafeLeft = Animator.StringToHash("StrafeLeft");
    private static readonly int StrafeRight = Animator.StringToHash("StrafeRight");

    private readonly List<AnimatorClipInfo> clipInfo = new();
    private Animator animator;
    private CharacterMovement movement;
    private CharacterController capsule;
    private Foot left, right;
    private int groundMask;
    private int untilPitchShift = 3;
    private bool raisePitch = true;

    private struct Foot
    {
        public Transform Sole;
        public bool UseAnkle;
        public bool ContactPending;
        public float NextContactTime;
    }

    public void Bind(Animator source, CharacterMovement characterMovement, CharacterController controller)
    {
        animator = source;
        movement = characterMovement;
        capsule = controller;
        groundMask = Physics.DefaultRaycastLayers & ~(1 << movement.gameObject.layer);
        left = CreateFoot(HumanBodyBones.LeftToes, HumanBodyBones.LeftFoot);
        right = CreateFoot(HumanBodyBones.RightToes, HumanBodyBones.RightFoot);
    }

    private Foot CreateFoot(HumanBodyBones toes, HumanBodyBones ankle)
    {
        Transform sole = animator.GetBoneTransform(toes);
        return new Foot
        {
            Sole = sole != null ? sole : animator.GetBoneTransform(ankle),
            UseAnkle = sole == null
        };
    }

    // FBX gait markers describe the evaluated foot after any blend-tree mirroring.
    public void PlayFootstep(AnimationEvent contact)
    {
        if (!CanPlayFootsteps() || !contact.isFiredByAnimator || !IsDominantClip(contact)) return;

        if (contact.intParameter == 0) left.ContactPending = true;
        else if (contact.intParameter == 1) right.ContactPending = true;
    }

    private bool IsDominantClip(AnimationEvent contact)
    {
        int state = contact.animatorStateInfo.shortNameHash;
        if (state != Locomotion && state != StrafeLeft && state != StrafeRight) return false;

        clipInfo.Clear();
        bool useNext = animator.IsInTransition(0) &&
            animator.GetAnimatorTransitionInfo(0).normalizedTime >= 0.5f;
        if (useNext)
        {
            if (animator.GetNextAnimatorStateInfo(0).fullPathHash != contact.animatorStateInfo.fullPathHash)
                return false;
            animator.GetNextAnimatorClipInfo(0, clipInfo);
        }
        else
        {
            if (animator.GetCurrentAnimatorStateInfo(0).fullPathHash != contact.animatorStateInfo.fullPathHash)
                return false;
            animator.GetCurrentAnimatorClipInfo(0, clipInfo);
        }

        AnimatorClipInfo dominant = default;
        foreach (var candidate in clipInfo)
        {
            if (candidate.weight > dominant.weight)
                dominant = candidate;
        }
        return dominant.weight >= 0.45f && dominant.clip == contact.animatorClipInfo.clip;
    }

    private bool CanPlayFootsteps()
    {
        if (!isActiveAndEnabled || GameplayPauseController.IsPaused ||
            movement == null || !movement.isActiveAndEnabled || !movement.HasGroundSupport ||
            capsule == null || !capsule.enabled)
            return false;

        Vector3 velocity = capsule.velocity;
        velocity.y = 0f;
        return velocity.sqrMagnitude >= 0.04f;
    }

    private void LateUpdate()
    {
        if (!left.ContactPending && !right.ContactPending) return;
        if (CanPlayFootsteps())
        {
            PlayContact(ref left);
            PlayContact(ref right);
        }
        left.ContactPending = right.ContactPending = false;
    }

    private void OnDisable() => left.ContactPending = right.ContactPending = false;

    private void PlayContact(ref Foot foot)
    {
        if (!foot.ContactPending || foot.Sole == null || Time.time < foot.NextContactTime) return;

        const float probeAbove = 0.20f;
        // Animated toes can sit above the grounded capsule's support plane,
        // particularly on the downhill side of the AI's wider strafe pose.
        const float probeBelow = 0.35f;
        Vector3 sole = foot.Sole.position - (foot.UseAnkle ? Vector3.up * 0.07f : Vector3.zero);
        if (!Physics.Raycast(sole + Vector3.up * probeAbove, Vector3.down, out var hit,
            probeAbove + probeBelow, groundMask, QueryTriggerInteraction.Ignore) ||
            Vector3.Angle(hit.normal, Vector3.up) > capsule.slopeLimit ||
            hit.collider.GetComponentInParent<CharacterMovement>() != null)
            return;

        foot.NextContactTime = Time.time + MinimumRepeatTime;
        float pitch = 1f;
        if (--untilPitchShift == 0)
        {
            pitch = raisePitch ? 1.06f : 0.94f;
            raisePitch = !raisePitch;
            untilPitchShift = 3;
        }
        AudioManager.PlayWorld(AudioManager.Cue.Footstep, movement, hit.point, pitch);
    }
}
