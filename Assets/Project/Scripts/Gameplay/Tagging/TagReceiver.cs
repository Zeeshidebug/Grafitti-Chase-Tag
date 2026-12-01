
using UnityEngine;

public class TagReceiver : MonoBehaviour
{
    [Header("Round Controller")]
    [SerializeField] private RoundController roundController;

    [SerializeField] private Animator animator;

    [Header("Tag VFX")]
    [SerializeField] private ParticleSystem tagSmokeMain;
    [SerializeField] private Transform tagSmokePoint;

    public bool RoundIsPlaying =>
        roundController != null &&
        roundController.CurrentState == RoundState.Playing;

    public void ResetForRound()
    {
        if (tagSmokeMain != null)
            tagSmokeMain.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
    }

    public void ReceiveTag()
    {
        if (!RoundIsPlaying)
            return;

        if (animator != null) animator.SetTrigger("Tagged");
        if (tagSmokeMain != null)
        {
            FollowTarget.Bind(tagSmokeMain, tagSmokePoint, null);
            tagSmokeMain.Play(true);
        }

        // End the round
        roundController.EndRound(RoundWinner.Chaser);
    }
}
