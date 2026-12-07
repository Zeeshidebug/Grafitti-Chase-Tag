using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class MenuOptionsPanel : MonoBehaviour
{
    [SerializeField] private ScrollRect scroll;
    [SerializeField] private RectTransform volumeSection, howToPlaySection, controlsSection;
    [SerializeField] private Slider masterSlider, bgmSlider, sfxSlider;
    [SerializeField] private TMP_Text masterValue, bgmValue, sfxValue;
    [SerializeField] private Selectable volumeFocus;

    private System.Action requestClose;
    private System.Func<bool> isTransitioning;
    private bool hasScrollLayout;
    private float viewportHeight, contentHeight, scrollPosition;

    internal void Bind(MainMenuController controller) => Bind(controller.CloseOptions, () => controller.IsTransitioning);

    internal void Bind(System.Action close, System.Func<bool> transitioning)
    {
        requestClose = close;
        isTransitioning = transitioning;
    }

    private void Awake()
    {
        BindSlider(masterSlider);
        BindSlider(bgmSlider);
        BindSlider(sfxSlider);
        if (scroll != null && scroll.verticalScrollbar != null)
            BindFocus(scroll.verticalScrollbar, false);
    }

    private void BindSlider(Slider slider)
    {
        if (slider == null) return;
        slider.minValue = 0f;
        slider.maxValue = 100f;
        slider.wholeNumbers = true;
        BindFocus(slider, true);
    }

    private void BindFocus(Selectable selectable, bool scrollIntoView)
    {
        var relay = selectable.gameObject.AddComponent<MenuOptionsFocus>();
        relay.Bind(this, scrollIntoView);
    }

    private void OnEnable()
    {
        Canvas.willRenderCanvases += PreserveScrollOnResize;
        RefreshVolume();
        if (masterSlider != null) masterSlider.onValueChanged.AddListener(SetMaster);
        if (bgmSlider != null) bgmSlider.onValueChanged.AddListener(SetBgm);
        if (sfxSlider != null) sfxSlider.onValueChanged.AddListener(SetSfx);
    }

    private void OnDisable()
    {
        Canvas.willRenderCanvases -= PreserveScrollOnResize;
        hasScrollLayout = false;
        if (masterSlider != null) masterSlider.onValueChanged.RemoveListener(SetMaster);
        if (bgmSlider != null) bgmSlider.onValueChanged.RemoveListener(SetBgm);
        if (sfxSlider != null) sfxSlider.onValueChanged.RemoveListener(SetSfx);
        AudioManager.Instance?.SaveVolumeSettings();
    }

    internal Selectable Open(bool tutorial, Selectable back)
    {
        Scrollbar scrollbar = scroll != null ? scroll.verticalScrollbar : null;
        if (sfxSlider != null && back != null)
        {
            var sliderNavigation = sfxSlider.navigation;
            sliderNavigation.selectOnDown = back;
            sfxSlider.navigation = sliderNavigation;
        }
        if (back != null)
        {
            var backNavigation = back.navigation;
            backNavigation.selectOnUp = sfxSlider;
            if (scrollbar != null)
                backNavigation.selectOnRight = scrollbar;
            back.navigation = backNavigation;
        }
        if (scrollbar != null)
        {
            var scrollbarNavigation = scrollbar.navigation;
            scrollbarNavigation.selectOnLeft = back;
            scrollbar.navigation = scrollbarNavigation;
        }
        if (scroll != null)
        {
            Canvas.ForceUpdateCanvases();
            if (scroll.content != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(scroll.content);
            scroll.StopMovement();
            scroll.verticalNormalizedPosition = 1f;
            RectTransform tutorialSection = howToPlaySection != null ? howToPlaySection : controlsSection;
            ScrollTo(tutorial ? tutorialSection : volumeSection, alignTop: true);
            CaptureScrollLayout();
        }
        if (tutorial)
            return scrollbar != null ? scrollbar : back;

        return volumeFocus != null ? volumeFocus : masterSlider != null ? masterSlider : back;
    }

    internal void RequestClose() => requestClose?.Invoke();

    internal void Focus(RectTransform target)
    {
        if (isTransitioning != null && !isTransitioning())
            ScrollTo(target, alignTop: false);
    }

    private RectTransform Viewport => scroll.viewport != null ? scroll.viewport : (RectTransform)scroll.transform;

    private void PreserveScrollOnResize()
    {
        if (scroll == null || scroll.content == null) return;

        if (hasScrollLayout && (!Mathf.Approximately(viewportHeight, Viewport.rect.height) ||
                                !Mathf.Approximately(contentHeight, scroll.content.rect.height)))
        {
            // ScrollRect keeps a pixel offset when its layout changes.
            // Reapply the prior position in the new scrollable range without halting inertia.
            Vector2 velocity = scroll.velocity;
            scroll.verticalNormalizedPosition = scrollPosition;
            scroll.velocity = velocity;
        }
        CaptureScrollLayout();
    }

    private void CaptureScrollLayout()
    {
        if (scroll == null || scroll.content == null) return;
        viewportHeight = Viewport.rect.height;
        contentHeight = scroll.content.rect.height;
        scrollPosition = Mathf.Clamp01(scroll.verticalNormalizedPosition);
        hasScrollLayout = true;
    }

    private void ScrollTo(RectTransform target, bool alignTop)
    {
        if (scroll == null || scroll.content == null || target == null) return;
        RectTransform viewport = Viewport;
        Bounds contentBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, scroll.content);
        float hiddenHeight = contentBounds.size.y - viewport.rect.height;
        if (hiddenHeight <= 0f) return;

        Bounds targetBounds = RectTransformUtility.CalculateRelativeRectTransformBounds(viewport, target);
        float shift = 0f;
        if (alignTop || targetBounds.max.y > viewport.rect.yMax)
            shift = viewport.rect.yMax - targetBounds.max.y;
        else if (targetBounds.min.y < viewport.rect.yMin)
            shift = viewport.rect.yMin - targetBounds.min.y;

        scroll.StopMovement();
        scroll.verticalNormalizedPosition = Mathf.Clamp01(scroll.verticalNormalizedPosition - shift / hiddenHeight);
    }

    private void RefreshVolume()
    {
        var audio = AudioManager.Instance;
        SetDisplay(masterSlider, masterValue, Mathf.RoundToInt((audio?.MasterVolume ?? 1f) * 100f));
        SetDisplay(bgmSlider, bgmValue, Mathf.RoundToInt((audio?.BgmVolume ?? 1f) * 100f));
        SetDisplay(sfxSlider, sfxValue, Mathf.RoundToInt((audio?.SfxVolume ?? 1f) * 100f));
    }

    private static void SetDisplay(Slider slider, TMP_Text label, int value)
    {
        if (slider != null) slider.SetValueWithoutNotify(value);
        if (label != null) label.text = $"{value}%";
    }

    private void SetMaster(float value)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.MasterVolume = value / 100f;
        SetDisplay(masterSlider, masterValue, (int)value);
    }

    private void SetBgm(float value)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.BgmVolume = value / 100f;
        SetDisplay(bgmSlider, bgmValue, (int)value);
    }

    private void SetSfx(float value)
    {
        if (AudioManager.Instance != null) AudioManager.Instance.SfxVolume = value / 100f;
        SetDisplay(sfxSlider, sfxValue, (int)value);
    }
}
