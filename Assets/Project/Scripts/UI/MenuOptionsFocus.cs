using UnityEngine;
using UnityEngine.EventSystems;

public sealed class MenuOptionsFocus : MonoBehaviour, ISelectHandler, ICancelHandler
{
    private MenuOptionsPanel panel;
    private bool scrollIntoView;

    internal void Bind(MenuOptionsPanel owner, bool followFocus)
    {
        panel = owner;
        scrollIntoView = followFocus;
    }

    public void OnSelect(BaseEventData eventData)
    {
        if (scrollIntoView && !(eventData is PointerEventData))
            panel.Focus((RectTransform)transform);
    }

    public void OnCancel(BaseEventData eventData) => panel.RequestClose();
}
