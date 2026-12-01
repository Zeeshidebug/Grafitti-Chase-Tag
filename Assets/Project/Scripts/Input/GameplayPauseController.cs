using System.Collections;
using Unity.Cinemachine;
using UnityEngine;
using UnityEngine.SceneManagement;

// Only the gameplay player owns pause and the desktop cursor.
[RequireComponent(typeof(PlayerInputHandler))]
[DefaultExecutionOrder(-210)]
public class GameplayPauseController : MonoBehaviour
{
    [SerializeField] private CinemachineInputAxisController cameraInput;
    [SerializeField] private CinemachineBrain cameraBrain;
    [SerializeField] private RoundController roundController;
    [SerializeField] private GameplayPausePresentation presentation;
    [SerializeField, Min(0f)] private float pauseReopenCooldown = 2.5f;

    private enum PausePhase { Running, Menu, Closing, Countdown, Leaving }

    private PlayerInputHandler input;
    private PausePhase phase;
    private Coroutine transition;
    private bool hasFocus;
    private bool suspendedCameraInput;
    private bool countdownCameraClock;
    private bool previousAxisClock, previousBrainClock;
    private float previousTimeScale;
    private double reopenAt;
    private int lastBackFrame = -1;

    public static bool IsPaused => Time.timeScale == 0f;
    public static float UnpausedUnscaledDeltaTime => IsPaused ? 0f : Time.unscaledDeltaTime;

    private void Awake() => input = GetComponent<PlayerInputHandler>();

    private void Start()
    {
        if (roundController == null)
        {
            // Older gameplay scenes did not assign the pause controller's round.
            // Resolve only an unambiguous owner in this scene.
            foreach (var candidate in FindObjectsByType<RoundController>(FindObjectsSortMode.None))
            {
                if (candidate.gameObject.scene != gameObject.scene) continue;
                if (roundController != null)
                {
                    roundController = null;
                    break;
                }
                roundController = candidate;
            }
        }
        input.BindRoundController(roundController);
    }

    private void OnEnable() => hasFocus = Application.isFocused;

    private void Update()
    {
        if (hasFocus && input.PausePressed)
        {
            if (phase == PausePhase.Menu)
                RequestBack();
            else if (phase == PausePhase.Running && !IsPaused && Time.unscaledTimeAsDouble >= reopenAt)
                OpenPause();
        }

        bool countdownLook = phase == PausePhase.Countdown && IsRoundPlaying();
        SetCapture(hasFocus && (!IsPaused || countdownLook) && !input.FreeCursorHeld);
    }

    private void OpenPause()
    {
        phase = PausePhase.Menu;
        lastBackFrame = Time.frameCount;
        previousTimeScale = Time.timeScale;
        Time.timeScale = 0f;
        SetCapture(false);
        AudioManager.BeginPauseMusic(roundController);
        AudioManager.Play(AudioManager.Cue.ButtonClick, this);
        if (presentation != null) presentation.Open();
    }

    public void RequestBack()
    {
        if (phase != PausePhase.Menu || lastBackFrame == Time.frameCount) return;
        lastBackFrame = Time.frameCount;
        if (presentation == null || !presentation.TryBack()) RequestResume();
    }

    public void RequestResume()
    {
        if (phase != PausePhase.Menu) return;
        phase = PausePhase.Closing;
        AudioManager.Play(AudioManager.Cue.ButtonClick, this);
        if (presentation != null) transition = StartCoroutine(ResumeRoutine());
        else RestoreGameplay();
    }

    public void RequestMainMenu()
    {
        if (phase != PausePhase.Menu) return;
        phase = PausePhase.Leaving;
        AudioManager.Play(AudioManager.Cue.ButtonClick, this);
        transition = StartCoroutine(LoadMainMenu());
    }

    private IEnumerator ResumeRoutine()
    {
        yield return presentation.Close();

        phase = PausePhase.Countdown;
        if (IsRoundPlaying()) SetCountdownCameraClock(true);
        for (int count = 3; count > 0; count--)
        {
            presentation.ShowCountdown(count);
            AudioManager.Play(AudioManager.Cue.TimeTick, this);
            yield return new WaitForSecondsRealtime(1f);
        }

        presentation.ShowCountdown(0);
        AudioManager.Cancel(AudioManager.Cue.TimeTick, this);
        AudioManager.Play(AudioManager.Cue.RoundStart, this);
        RestoreGameplay();
    }

    private void RestoreGameplay()
    {
        transition = null;
        SetCountdownCameraClock(false);
        input.IgnorePausedActionsUntilReleased();
        Time.timeScale = previousTimeScale;
        AudioManager.EndPauseMusic(roundController);
        phase = PausePhase.Running;
        reopenAt = Time.unscaledTimeAsDouble + pauseReopenCooldown;
    }

    private IEnumerator LoadMainMenu()
    {
        if (presentation != null) yield return presentation.CoverForMainMenu();
        AudioManager.AbandonRoundMusic(roundController);
        // Leave gameplay frozen until scene activation tears down its controllers.
        yield return SceneManager.LoadSceneAsync("MainMenu", LoadSceneMode.Single);
    }

    private bool IsRoundPlaying() => roundController == null || roundController.CurrentState == RoundState.Playing;

    private void OnApplicationFocus(bool focused)
    {
        hasFocus = focused;
        if (!focused && isActiveAndEnabled) SetCapture(false);
    }

    private void SetCountdownCameraClock(bool active)
    {
        if (countdownCameraClock == active) return;
        countdownCameraClock = active;
        if (active)
        {
            if (cameraBrain == null && Camera.main != null)
                cameraBrain = Camera.main.GetComponent<CinemachineBrain>();
            if (cameraInput != null)
            {
                previousAxisClock = cameraInput.IgnoreTimeScale;
                cameraInput.IgnoreTimeScale = true;
            }
            if (cameraBrain != null)
            {
                previousBrainClock = cameraBrain.IgnoreTimeScale;
                cameraBrain.IgnoreTimeScale = true;
            }
        }
        else
        {
            if (cameraInput != null) cameraInput.IgnoreTimeScale = previousAxisClock;
            if (cameraBrain != null) cameraBrain.IgnoreTimeScale = previousBrainClock;
        }
    }

    private void SetCapture(bool capture)
    {
        SetCursor(capture);
        if (cameraInput == null) return;

        bool allowLook = capture && IsRoundPlaying();
        if (!allowLook && cameraInput.enabled)
        {
            cameraInput.enabled = false;
            suspendedCameraInput = true;
        }
        else if (allowLook && suspendedCameraInput)
            RestoreCameraInput();
    }

    private static void SetCursor(bool capture)
    {
        var mode = capture ? CursorLockMode.Locked : CursorLockMode.None;
        if (Cursor.lockState != mode) Cursor.lockState = mode;
        bool visible = !capture;
        if (Cursor.visible != visible) Cursor.visible = visible;
    }

    private void RestoreCameraInput()
    {
        if (suspendedCameraInput && cameraInput != null)
            cameraInput.enabled = true;
        suspendedCameraInput = false;
    }

    private void OnDisable()
    {
        if (transition != null) StopCoroutine(transition);
        transition = null;
        if (phase != PausePhase.Running)
        {
            Time.timeScale = previousTimeScale;
            AudioManager.EndPauseMusic(roundController);
            phase = PausePhase.Running;
            if (presentation != null) presentation.ResetPresentation();
        }
        SetCountdownCameraClock(false);
        RestoreCameraInput();
        SetCursor(false);
    }
}
