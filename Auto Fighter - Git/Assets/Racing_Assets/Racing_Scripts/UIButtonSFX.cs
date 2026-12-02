using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

[DisallowMultipleComponent]
public class UIButtonSfx : MonoBehaviour, IPointerEnterHandler, IPointerClickHandler
{
    private Button _btn;

    void Awake()
    {
        _btn = GetComponent<Button>();
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        RacingUISoundManager.Instance?.PlayHover();
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (_btn != null && !_btn.interactable)
            RacingUISoundManager.Instance?.PlayUnableToPurchase();
    }
}
