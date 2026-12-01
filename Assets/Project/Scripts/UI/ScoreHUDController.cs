
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public class ScoreHUDController : MonoBehaviour
{
    [Header("Dependencies")]
    [SerializeField] private ScoreController scoreController;
    [SerializeField] private RoleController playerRoleController;
    [SerializeField] private RoleController aiRoleController;
    [SerializeField] private RoundController roundController;
    [SerializeField] private BuffNerfSpawner tokenSpawner;

    [Header("Score Text")]
    [SerializeField] private TMP_Text playerScoreText;
    [SerializeField] private TMP_Text enemyScoreText;

    [Header("Role Text")]
    [SerializeField] private TMP_Text playerRoleText;
    [SerializeField] private TMP_Text enemyRoleText;

    [Header("Timer Text")]
    [SerializeField] private TMP_Text timerText;

    [Header("Role Colors")]
    [SerializeField] private Color chaserColor = Color.red;
    [SerializeField] private Color evaderColor = Color.cyan;

    [Header("Role Artwork")]
    [SerializeField] private Image playerRoleBackground;
    [SerializeField] private Image enemyRoleBackground;
    [SerializeField] private Sprite leftChaser, leftEvader, rightChaser, rightEvader;

    private const int WarningSeconds = 10;
    private int previousRemainingSeconds;
    private bool timerWasRunning;
    private CanvasGroup tokenNotice;
    private Coroutine tokenNoticeRoutine;
    private static readonly Vector2 NoticePosition = new(0f, -9f);

    private void Awake()
    {
        if (tokenSpawner == null)
            TryGetComponent(out tokenSpawner);
    }

    private void OnEnable()
    {
        if (tokenSpawner == null) return;
        tokenSpawner.TokensSpawned += ShowTokenNotice;
        tokenSpawner.SpawningStopped += HideTokenNotice;
    }

    private void OnDisable()
    {
        if (tokenSpawner != null)
        {
            tokenSpawner.TokensSpawned -= ShowTokenNotice;
            tokenSpawner.SpawningStopped -= HideTokenNotice;
        }
        HideTokenNotice();
    }

    private void Update()
    {
        UpdateScores();
        UpdateRoles();
        UpdateTimer();
    }

    private void UpdateScores()
    {
        playerScoreText.text = scoreController.PlayerScore.ToString();
        enemyScoreText.text = scoreController.AIScore.ToString();
    }

    private void UpdateRoles()
    {
        if (playerRoleBackground != null)
        {
            playerRoleBackground.sprite = playerRoleController.IsChaser ? leftChaser : leftEvader;
            enemyRoleBackground.sprite = aiRoleController.IsChaser ? rightChaser : rightEvader;
            playerRoleText.text = playerRoleController.IsChaser ? "CHASER" : "EVADER";
            enemyRoleText.text = aiRoleController.IsChaser ? "CHASER" : "EVADER";
            playerRoleText.color = enemyRoleText.color = Color.white;
        }
        else
        {
            UpdateRoleDisplay(playerRoleController, playerRoleText);
            UpdateRoleDisplay(aiRoleController, enemyRoleText);
        }
    }

    private void UpdateRoleDisplay(
        RoleController roleController,
        TMP_Text roleText)
    {
        if (roleController.IsChaser)
        {
            roleText.color = chaserColor;
        }
        else if (roleController.IsEvader)
        {
            roleText.color = evaderColor;
        }
    }

    private void UpdateTimer()
    {
        int remainingSeconds =
            Mathf.CeilToInt(roundController.RemainingTime);

        int minutes = remainingSeconds / 60;
        int seconds = remainingSeconds % 60;

        timerText.text = $"{minutes:00}:{seconds:00}";

        bool timerRunning = roundController.CurrentState == RoundState.Playing;
        if (timerRunning && !GameplayPauseController.IsPaused &&
            remainingSeconds > 0 && remainingSeconds <= WarningSeconds &&
            (!timerWasRunning || remainingSeconds < previousRemainingSeconds))
            AudioManager.PlayGameplay(AudioManager.Cue.TimeTick, this);
        else if (!timerRunning && timerWasRunning)
            AudioManager.Cancel(AudioManager.Cue.TimeTick, this, stopPlaying: true);

        previousRemainingSeconds = remainingSeconds;
        timerWasRunning = timerRunning;
    }

    private void ShowTokenNotice(int count)
    {
        if (count <= 0 || timerText == null) return;
        if (tokenNotice == null)
            CreateTokenNotice();
        if (tokenNoticeRoutine != null)
            StopCoroutine(tokenNoticeRoutine);

        AudioManager.PlayGameplay(AudioManager.Cue.TokenSpawn, this);
        tokenNoticeRoutine = StartCoroutine(AnimateTokenNotice());
    }

    private void CreateTokenNotice()
    {
        var root = new GameObject("Token Spawn Notice", typeof(RectTransform), typeof(CanvasGroup), typeof(Image));
        var frame = (RectTransform)root.transform;
        frame.SetParent(timerText.rectTransform.parent, false);
        frame.anchorMin = frame.anchorMax = new Vector2(0.5f, 0f);
        frame.pivot = new Vector2(0.5f, 1f);
        frame.anchoredPosition = NoticePosition;
        frame.sizeDelta = new Vector2(274f, 44f);

        var background = root.GetComponent<Image>();
        background.color = new Color32(27, 18, 50, 245);
        background.raycastTarget = false;

        tokenNotice = root.GetComponent<CanvasGroup>();
        tokenNotice.interactable = tokenNotice.blocksRaycasts = false;

        var stripe = new GameObject("Accent", typeof(RectTransform), typeof(Image));
        var stripeRect = (RectTransform)stripe.transform;
        stripeRect.SetParent(frame, false);
        stripeRect.anchorMin = new Vector2(0f, 0f);
        stripeRect.anchorMax = new Vector2(1f, 0f);
        stripeRect.pivot = new Vector2(0.5f, 0f);
        stripeRect.sizeDelta = new Vector2(0f, 3f);
        stripeRect.anchoredPosition = Vector2.zero;
        var accent = stripe.GetComponent<Image>();
        accent.color = new Color32(97, 241, 231, 255);
        accent.raycastTarget = false;

        var label = new GameObject("Label", typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.rectTransform.SetParent(frame, false);
        label.rectTransform.anchorMin = Vector2.zero;
        label.rectTransform.anchorMax = Vector2.one;
        label.rectTransform.offsetMin = new Vector2(8f, 3f);
        label.rectTransform.offsetMax = new Vector2(-8f, 0f);
        label.font = timerText.font;
        label.fontSize = 26f;
        label.alignment = TextAlignmentOptions.Center;
        label.color = new Color32(223, 255, 252, 255);
        label.raycastTarget = false;
        label.text = "TOKENS SPAWNED!";
    }

    private IEnumerator AnimateTokenNotice()
    {
        const float enter = 0.2f;
        const float hold = 1.9f;
        const float fade = 0.26f;
        var frame = (RectTransform)tokenNotice.transform;
        tokenNotice.gameObject.SetActive(true);
        for (float elapsed = 0f; elapsed < enter + hold + fade; elapsed += Time.deltaTime)
        {
            float t = Mathf.Clamp01(elapsed / enter);
            float overshoot = 1f + 2.7f * (t - 1f) * (t - 1f) * (t - 1f) + 1.7f * (t - 1f) * (t - 1f);
            float exit = Mathf.Clamp01((elapsed - enter - hold) / fade);
            tokenNotice.alpha = Mathf.SmoothStep(0.4f, 1f, t) * (1f - exit);
            frame.localScale = Vector3.one * Mathf.LerpUnclamped(0.84f, 1f, overshoot);
            frame.anchoredPosition = NoticePosition + Vector2.down * Mathf.Lerp(8f, 0f, t);
            yield return null;
        }
        tokenNotice.gameObject.SetActive(false);
        tokenNoticeRoutine = null;
    }

    private void HideTokenNotice()
    {
        AudioManager.Cancel(AudioManager.Cue.TokenSpawn, this, stopPlaying: true);
        if (tokenNoticeRoutine != null)
        {
            StopCoroutine(tokenNoticeRoutine);
            tokenNoticeRoutine = null;
        }
        if (tokenNotice != null)
            tokenNotice.gameObject.SetActive(false);
    }
}
