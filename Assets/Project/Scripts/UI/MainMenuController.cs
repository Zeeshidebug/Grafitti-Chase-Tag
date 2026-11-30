using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

public class MainMenuController : MonoBehaviour
{
    [Header("Panels")]
    [SerializeField] private GameObject mainMenuPanel;
    [SerializeField] private GameObject creditsPanel;
    [SerializeField] private GameObject optionsPanel;
    [SerializeField] private MenuOptionsPanel options;
    [SerializeField] private MenuInkWipe wipe;

    [Header("Scene entry")]
    [SerializeField] private RoundIrisOverlay entryIris;
    [Tooltip("Disable when an intro will call RevealMenu after it finishes.")]
    [SerializeField] private bool autoRevealOnStart = true;
    [Min(0f)][SerializeField] private float entryHoldDuration = 0.12f;
    [Min(0.01f)][SerializeField] private float entryRevealDuration = 0.65f;

    [Header("Controls")]
    [SerializeField] private MenuButtonFeedback play;
    [SerializeField] private MenuButtonFeedback credits;
    [SerializeField] private MenuButtonFeedback back;
    [SerializeField] private MenuButtonFeedback exit;
    [SerializeField] private MenuButtonFeedback volume, controls, optionsBack;

    [Header("Player Records")]
    [SerializeField] private TMP_Text fastestChaseText, winsText, lossesText;

    public bool IsTransitioning { get; private set; }
    public string EntryPhase { get; private set; } = "Covered";
    private bool revealRequested;
    private MenuButtonFeedback returnFocus;

    private enum Destination { Gameplay, Credits, Volume, Controls, Home, Exit }

    private void Awake()
    {
        wipe.SetCoverage(0f);
        wipe.raycastTarget = false;
        IsTransitioning = entryIris != null;
        if (entryIris != null) entryIris.SetReveal(0f);
        if (options != null) options.Bind(this);
        RefreshPlayerRecords();
    }

    private IEnumerator Start()
    {
        Time.timeScale = 1f;
        Cursor.lockState = CursorLockMode.None;
        Cursor.visible = true;
        var events = EventSystem.current;
        if (entryIris != null)
        {
            if (events != null)
            {
                events.sendNavigationEvents = false;
                events.SetSelectedGameObject(null);
            }
            // Always present a covered frame, even when launched directly.
            yield return null;
            if (autoRevealOnStart) revealRequested = true;
            while (!revealRequested) yield return null;
            yield return new WaitForSecondsRealtime(Mathf.Max(0f, entryHoldDuration));
            EntryPhase = "Opening";
            AudioManager.Play(AudioManager.Cue.SimpleWhoosh2, this);
            for (float elapsed = 0f; elapsed < entryRevealDuration; elapsed += Time.unscaledDeltaTime)
            {
                entryIris.SetReveal(Mathf.SmoothStep(0f, 1f, elapsed / entryRevealDuration));
                yield return null;
            }
            entryIris.SetReveal(1f);
        }
        EntryPhase = "Ready";
        AudioManager.PlayMainMenuMusic(this);
        if (events != null)
        {
            events.sendNavigationEvents = true;
            events.SetSelectedGameObject(play.gameObject);
        }
        IsTransitioning = false;
    }

    // Safe before Start or when called repeatedly by a future intro/Timeline.
    public void RevealMenu() => revealRequested = true;

    public void PlayGame() => Go(Destination.Gameplay, play);
    public void OpenCredits() => Go(Destination.Credits, credits);
    public void OpenVolume()
    {
        if (optionsPanel != null && options != null) Go(Destination.Volume, volume);
    }

    public void OpenControls()
    {
        if (optionsPanel != null && options != null) Go(Destination.Controls, controls);
    }

    public void ExitGame() => Go(Destination.Exit, exit);
    public void CloseCredits()
    {
        if (creditsPanel.activeSelf) Go(Destination.Home, back);
    }

    public void CloseOptions()
    {
        if (optionsPanel != null && optionsPanel.activeSelf)
            Go(Destination.Home, optionsBack);
    }

    public void CloseSubmenu()
    {
        if (optionsPanel != null && optionsPanel.activeSelf) CloseOptions();
        else CloseCredits();
    }

    private void RefreshPlayerRecords()
    {
        int milliseconds = PlayerRecords.FastestChaseMilliseconds;
        if (fastestChaseText != null)
        {
            fastestChaseText.text = milliseconds < 0
                ? "--:--.--"
                : $"{milliseconds / 60000:00}:{milliseconds / 1000 % 60:00}.{milliseconds / 10 % 100:00}";
        }
        if (winsText != null) winsText.text = PlayerRecords.MatchWins.ToString();
        if (lossesText != null) lossesText.text = PlayerRecords.MatchLosses.ToString();
    }

    private void Go(Destination destination, MenuButtonFeedback button)
    {
        if (!IsTransitioning && button != null && button.isActiveAndEnabled)
            StartCoroutine(Transition(destination, button));
    }

    private IEnumerator Transition(Destination destination, MenuButtonFeedback button)
    {
        const float stampDuration = 0.10f;
        const float coverDuration = 0.30f;
        IsTransitioning = true;
        if (destination == Destination.Gameplay || destination == Destination.Exit)
            AudioManager.FadeSceneMusic(this, stampDuration + coverDuration);
        play.CancelHoverAudio();
        credits.CancelHoverAudio();
        back.CancelHoverAudio();
        exit.CancelHoverAudio();
        if (volume != null) volume.CancelHoverAudio();
        if (controls != null) controls.CancelHoverAudio();
        if (optionsBack != null) optionsBack.CancelHoverAudio();
        AudioManager.Play(AudioManager.Cue.ButtonClick, this);
        var events = EventSystem.current;
        if (events != null) events.sendNavigationEvents = false;
        wipe.raycastTarget = true;
        button.Stamp();
        yield return new WaitForSecondsRealtime(stampDuration);
        AudioManager.Play(AudioManager.Cue.TransitionOut, this);
        yield return Sweep(0f, 1f, coverDuration);
        yield return null; // Present a fully covered frame before Unity activates another scene.

        if (destination == Destination.Gameplay)
        {
            yield return SceneManager.LoadSceneAsync("Gameplay", LoadSceneMode.Single);
            yield break;
        }
        if (destination == Destination.Exit)
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
            // Some hosts keep the player running after a quit request.
            yield return null;
        }
        else
        {
            bool showCredits = destination == Destination.Credits;
            bool showOptions = destination == Destination.Volume || destination == Destination.Controls;
            if (events != null) events.SetSelectedGameObject(null);
            mainMenuPanel.SetActive(!showCredits && !showOptions);
            creditsPanel.SetActive(showCredits);
            if (optionsPanel != null) optionsPanel.SetActive(showOptions);

            GameObject selection;
            if (showOptions)
            {
                returnFocus = button;
                var backButton = optionsBack != null ? optionsBack.GetComponent<Selectable>() : null;
                var selected = options.Open(destination == Destination.Controls, backButton);
                selection = selected != null ? selected.gameObject : null;
            }
            else if (showCredits)
            {
                returnFocus = button;
                selection = back.gameObject;
            }
            else
            {
                selection = returnFocus != null ? returnFocus.gameObject : play.gameObject;
                returnFocus = null;
            }
            if (events != null) events.SetSelectedGameObject(selection);
        }
        AudioManager.Play(AudioManager.Cue.TransitionIn, this);
        yield return Sweep(1f, 0f, 0.26f);
        wipe.raycastTarget = false;
        if (events != null) events.sendNavigationEvents = true;
        IsTransitioning = false;
    }

    private IEnumerator Sweep(float from, float to, float duration)
    {
        float elapsed = 0f;
        while (elapsed < duration)
        {
            elapsed += Time.unscaledDeltaTime;
            wipe.SetCoverage(Mathf.SmoothStep(from, to, elapsed / duration));
            yield return null;
        }
        wipe.SetCoverage(to);
    }
}
