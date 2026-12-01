using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Rendering;
using UnityEngine.UI;

public sealed class GameplayPausePresentation : MonoBehaviour
{
    [SerializeField] private GameplayPauseController controller;
    [SerializeField] private GameObject overlay;
    [SerializeField] private Image blocker;
    [SerializeField] private RoundResultCover shade;
    [SerializeField] private RoundIrisOverlay iris;
    [SerializeField] private MenuInkWipe exitWipe;
    [SerializeField] private Volume blur;
    [SerializeField] private CanvasGroup pausePanel, confirmation, settings;
    [SerializeField] private MenuOptionsPanel optionsView;
    [SerializeField] private Button resume, options, mainMenu, yes, no, optionsBack;
    [SerializeField] private TMP_Text countdown;
    [SerializeField, Min(.01f)] private float entryDuration = .48f, panelDuration = .34f, irisDuration = .26f;
    [SerializeField, Min(.01f)] private float exitDuration = .4f;

    private enum Screen { Hidden, Moving, Pause, Options, Confirm, Countdown, Leaving }
    private Screen screen;
    private Coroutine movement;
    private RectTransform PauseRect => (RectTransform)pausePanel.transform;
    private RectTransform ConfirmRect => (RectTransform)confirmation.transform;
    private float Travel => blocker.rectTransform.rect.width + PauseRect.rect.width;
    private float Push => ConfirmRect.rect.width * .18f;
    private float CardScale => Mathf.Min(1.35f, blocker.rectTransform.rect.width / 1250f);

    private void Awake()
    {
        Action back = controller.RequestBack;
        optionsView.Bind(back, () => screen != Screen.Options);
        foreach (Button button in new[] { resume, options, mainMenu, yes, no, optionsBack })
            button.GetComponent<MenuButtonFeedback>().Bind(back, () =>
                screen != Screen.Pause && screen != Screen.Confirm && screen != Screen.Options);

        resume.onClick.AddListener(() => { if (screen == Screen.Pause) controller.RequestResume(); });
        options.onClick.AddListener(ShowOptions);
        mainMenu.onClick.AddListener(AskToLeave);
        yes.onClick.AddListener(() => { if (screen == Screen.Confirm) controller.RequestMainMenu(); });
        no.onClick.AddListener(() => { if (screen == Screen.Confirm) controller.RequestBack(); });
        optionsBack.onClick.AddListener(controller.RequestBack);
        ResetPresentation();
    }

    public void Open()
    {
        ResetPresentation();
        overlay.SetActive(true);
        blocker.raycastTarget = true;
        Canvas.ForceUpdateCanvases();
        shade.gameObject.SetActive(true);
        shade.Set(0f);
        pausePanel.gameObject.SetActive(true);
        SetInput(Screen.Moving, null);
        Pose(PauseRect, -Travel, 0, -10f, .94f, 1.07f);
        movement = StartCoroutine(Enter());
    }

    private IEnumerator Enter()
    {
        yield return Animate(entryDuration, t =>
        {
            float cover = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / .76f));
            shade.Set(cover);
            blur.weight = cover;
            float p = Mathf.Clamp01((t - .16f) / .84f);
            float impact = Mathf.Sin(p * Mathf.PI * 2f) * (1f - p);
            Pose(PauseRect, Mathf.LerpUnclamped(-Travel, 0f, Overshoot(p)), 0f, -10f * (1f - p) + 4f * impact,
                1f + .12f * impact, 1f - .1f * impact);
        });
        SetInput(Screen.Pause, resume);
        movement = null;
    }

    public bool TryBack()
    {
        switch (screen)
        {
            case Screen.Pause: return false;
            case Screen.Options:
                PlayClick(optionsBack);
                movement = StartCoroutine(SwitchOptions(false));
                break;
            case Screen.Confirm:
                PlayClick(no);
                movement = StartCoroutine(Confirm(false));
                break;
        }
        return true;
    }

    private void ShowOptions()
    {
        if (screen != Screen.Pause) return;
        PlayClick(options);
        movement = StartCoroutine(SwitchOptions(true));
    }

    private IEnumerator SwitchOptions(bool show)
    {
        SetInput(Screen.Moving, null);
        MenuButtonFeedback button = (show ? options : optionsBack).GetComponent<MenuButtonFeedback>();
        button.Stamp();
        yield return new WaitForSecondsRealtime(.1f);
        AudioManager.Play(AudioManager.Cue.TransitionOut, this);
        iris.gameObject.SetActive(true);
        yield return Animate(.19f, t => iris.SetReveal(1f - Ease(t)));
        settings.gameObject.SetActive(show);
        pausePanel.gameObject.SetActive(!show);
        Selectable next = show ? optionsView.Open(false, optionsBack) : options;
        AudioManager.Play(AudioManager.Cue.TransitionIn, this);
        yield return Animate(.22f, t => iris.SetReveal(Ease(t)));
        iris.gameObject.SetActive(false);
        SetInput(show ? Screen.Options : Screen.Pause, next);
        movement = null;
    }

    private void AskToLeave()
    {
        if (screen != Screen.Pause) return;
        PlayClick(mainMenu);
        mainMenu.GetComponent<MenuButtonFeedback>().Stamp();
        movement = StartCoroutine(Confirm(true));
    }

    private IEnumerator Confirm(bool show)
    {
        SetInput(Screen.Moving, null);
        confirmation.gameObject.SetActive(true);
        yield return Animate(panelDuration, t =>
        {
            float p = show ? t : 1f - t;
            float shove = Ease(p);
            float hit = Mathf.Sin(t * Mathf.PI * 2f) * (1f - t);
            float slide = show ? Overshoot(t) : 1f - Ease(t);
            Pose(ConfirmRect, Mathf.LerpUnclamped(Travel, Push, slide), 0f,
                (1f - p) * 9f + hit * 4f, 1f + hit * .11f, 1f - hit * .1f);
            Pose(PauseRect, -ConfirmRect.rect.width * .8f * shove, 0f,
                -8f * shove, 1f - .19f * shove, 1f - .19f * shove);
            pausePanel.alpha = Mathf.Lerp(1f, .37f, shove);
        });
        if (!show) confirmation.gameObject.SetActive(false);
        SetInput(show ? Screen.Confirm : Screen.Pause, show ? no : mainMenu);
        movement = null;
    }

    public IEnumerator Close()
    {
        SetInput(Screen.Moving, null);
        resume.GetComponent<MenuButtonFeedback>().Stamp();
        yield return new WaitForSecondsRealtime(.1f);
        iris.SetReveal(0f);
        iris.gameObject.SetActive(true);
        // The same translucent pause shade recedes through the iris as the panel exits.
        iris.transform.SetSiblingIndex(pausePanel.transform.GetSiblingIndex());
        shade.gameObject.SetActive(false);
        yield return Animate(Mathf.Max(panelDuration, irisDuration), t =>
        {
            float p = t * t;
            Pose(PauseRect, -Travel * p, 0f, -11f * p, 1f + .1f * p, 1f - .11f * p);
            float reveal = Ease(Mathf.Min(1f, t * Mathf.Max(panelDuration, irisDuration) / irisDuration));
            iris.SetReveal(reveal);
            blur.weight = 1f - reveal;
        });
        iris.gameObject.SetActive(false);
        pausePanel.gameObject.SetActive(false);
        SetInput(Screen.Countdown, null);
    }

    public void ShowCountdown(int remaining)
    {
        if (remaining <= 0)
        {
            ResetPresentation();
            return;
        }
        countdown.gameObject.SetActive(true);
        countdown.SetText("{0:0}", remaining);
        if (movement != null) StopCoroutine(movement);
        movement = StartCoroutine(PopCountdown());
    }

    private IEnumerator PopCountdown()
    {
        yield return Animate(.23f, t =>
        {
            float p = Overshoot(t);
            countdown.rectTransform.localScale = Vector3.one * Mathf.LerpUnclamped(.67f, 1f, p);
        });
        movement = null;
    }

    public IEnumerator CoverForMainMenu()
    {
        SetInput(Screen.Leaving, null);
        yes.GetComponent<MenuButtonFeedback>().Stamp();
        yield return new WaitForSecondsRealtime(.1f);
        AudioManager.Play(AudioManager.Cue.TransitionOut, this);
        exitWipe.gameObject.SetActive(true);
        yield return Animate(exitDuration, t => exitWipe.SetCoverage(Ease(t)));
        yield return null;
    }

    public void ResetPresentation()
    {
        if (movement != null) StopCoroutine(movement);
        movement = null;
        if (screen != Screen.Hidden) Select(null);
        screen = Screen.Hidden;
        blur.weight = 0;
        pausePanel.alpha = 1f;
        pausePanel.gameObject.SetActive(false);
        confirmation.gameObject.SetActive(false);
        settings.gameObject.SetActive(false);
        countdown.gameObject.SetActive(false);
        iris.gameObject.SetActive(false);
        iris.transform.SetAsLastSibling();
        exitWipe.gameObject.SetActive(false);
        exitWipe.SetCoverage(0);
        overlay.SetActive(false);
    }

    private void SetInput(Screen value, Selectable selection)
    {
        screen = value;
        Interact(pausePanel, value == Screen.Pause);
        Interact(confirmation, value == Screen.Confirm);
        Interact(settings, value == Screen.Options);
        Select(selection);
    }

    private static void Interact(CanvasGroup group, bool enabled) =>
        group.interactable = group.blocksRaycasts = enabled;

    private static void Select(Selectable selection)
    {
        if (EventSystem.current != null)
            EventSystem.current.SetSelectedGameObject(selection != null ? selection.gameObject : null);
    }

    private static void PlayClick(Button button) => AudioManager.Play(AudioManager.Cue.ButtonClick, button);
    private static float Ease(float t) => Mathf.SmoothStep(0f, 1f, t);

    private static float Overshoot(float t)
    {
        float x = t - 1f;
        return 1f + 2.2f * x * x * x + 1.2f * x * x;
    }

    private void Pose(RectTransform rect, float x, float y, float rotation, float sx, float sy)
    {
        rect.anchoredPosition = new Vector2(x, y);
        rect.localRotation = Quaternion.Euler(0f, 0f, rotation);
        rect.localScale = new Vector3(sx * CardScale, sy * CardScale, 1f);
    }

    private static IEnumerator Animate(float duration, Action<float> apply)
    {
        apply(0f);
        float start = Time.unscaledTime;
        while (Time.unscaledTime - start < duration)
        {
            yield return null;
            apply(Mathf.Clamp01((Time.unscaledTime - start) / duration));
        }
        apply(1f);
    }
}

