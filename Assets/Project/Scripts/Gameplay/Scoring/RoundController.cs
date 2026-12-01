using UnityEngine;

public class RoundController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private GameController gameController;
    [SerializeField] private BuffNerfSpawner buffNerfSpawner;
    [SerializeField] private RoundOutcomeVFX roundOutcomeVFX;
    [SerializeField] private RoundTransitionController roundTransitionController;

    [Header("Round")]
    [SerializeField] private float roundDuration = 120f;

    private float remainingTime;
    private RoundState currentState;

    public float RemainingTime => remainingTime;
    public RoundState CurrentState => currentState;

    private RoundWinner roundWinner = RoundWinner.None;

    public RoundWinner RoundWinner => roundWinner;

    private void Update()
    {
        if (currentState != RoundState.Playing || GameplayPauseController.IsPaused)
            return;

        remainingTime -= Time.deltaTime;

        if (remainingTime <= 0f)
        {
            remainingTime = 0f;
            EndRound(RoundWinner.Evader);
        }
    }

    public void PrepareRound()
    {
        remainingTime = roundDuration;
        roundWinner = RoundWinner.None;
        currentState = RoundState.Waiting;
    }

    public void StartRound()
    {
        PrepareRound();
        currentState = RoundState.Playing;
        AudioManager.StartRoundMusic(this);

        buffNerfSpawner.StartSpawning();
    }


    public void EndRound(RoundWinner winner)
    {
        if (currentState != RoundState.Playing)
            return;

        if (winner == RoundWinner.None)
            return;

        roundWinner = winner;
        currentState = RoundState.Finished;
        if (winner == RoundWinner.Chaser && gameController != null && gameController.PlayerIsChaser)
            PlayerRecords.RecordChase(roundDuration - remainingTime);
        AudioManager.EndRoundMusic(this, winner);

        buffNerfSpawner.StopSpawning();

        roundOutcomeVFX.ShowOutcome(
            roundWinner,
            () => roundTransitionController.PlayRoundTransition(roundWinner)
        );
    }

}
