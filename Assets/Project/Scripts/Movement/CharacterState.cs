using UnityEngine;

public class CharacterState : MonoBehaviour
{
    public LocomotionState CurrentState { get; private set; }
    public event System.Action<LocomotionState, LocomotionState> Changed;

    private void Awake()
    {
        CurrentState = LocomotionState.Grounded;
    }

    public void SetState(LocomotionState newState)
    {
        if (CurrentState == newState)
        {
            return;
        }

        var previous = CurrentState;
        CurrentState = newState;
        Changed?.Invoke(previous, newState);
    }
}
