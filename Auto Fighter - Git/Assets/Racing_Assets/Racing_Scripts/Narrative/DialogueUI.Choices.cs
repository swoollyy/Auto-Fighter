using System;
using System.Collections;
using System.Collections.Generic;
using AutoFighter.Core;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// Player response rows drawn in the existing dialogue text area.
/// Mouse and the virtual cursor click a row. Keyboard moves the highlight and confirms it.
/// </summary>
public partial class DialogueUI
{
    private const int MaxChoiceRows = DialogueChoiceOption.MaxCount;

    private RectTransform _choiceRoot;
    private readonly DialogueChoiceRow[] _choiceRows = new DialogueChoiceRow[MaxChoiceRows];
    private readonly List<RaycastResult> _choiceRaycasts = new List<RaycastResult>(8);
    private string[] _choiceOptions = System.Array.Empty<string>();
    private Action<int> _onChoiceSelected;
    private Coroutine _choiceRevealRoutine;
    private int _choiceCount;
    private int _selectedChoice;
    private bool _choicesInteractive;
    private bool _choiceConsumed;
    private bool _dialogueTextRaycastCached;
    private bool _hasDialogueTextRaycastCache;
    private float _choiceInputUnlockedAt;
    private Vector2 _lastChoicePointer;
    private bool _hasChoicePointerSample;

    /// <summary>True from the moment a choice prompt is requested until a response is picked or the box hides.</summary>
    public bool IsShowingChoices { get; private set; }

    /// <summary>
    /// Blank the speaker, clear the body line, and show up to 3 responses in the dialogue text area.
    /// Fires <paramref name="onSelected"/> once with the chosen index.
    /// </summary>
    public void SetChoicePrompt(
        Color blob1Fill,
        Color blob1Rim,
        Color blob2Fill,
        Color blob2Rim,
        string[] options,
        Action<int> onSelected)
    {
        HideChoices();

        _onChoiceSelected = onSelected;
        _choiceOptions = options ?? System.Array.Empty<string>();
        _choiceCount = Mathf.Clamp(_choiceOptions.Length, 0, MaxChoiceRows);
        _selectedChoice = 0;
        _choiceConsumed = false;
        _choicesInteractive = false;
        _hasChoicePointerSample = false;
        IsShowingChoices = _choiceCount > 0;
        _lineSetAtUnscaledTime = Time.unscaledTime;

        if (speakerText != null)
        {
            speakerText.text = "";
            speakerText.ForceMeshUpdate(true, true);
        }

        if (portraitImage != null)
            portraitImage.gameObject.SetActive(false);

        if (dialogueText != null)
        {
            if (!_hasDialogueTextRaycastCache)
            {
                _dialogueTextRaycastCached = dialogueText.raycastTarget;
                _hasDialogueTextRaycastCache = true;
            }
            dialogueText.raycastTarget = false;
            dialogueText.text = "";
            dialogueText.ForceMeshUpdate(true, true);
            TMPEffectCoordinator.ClearUnusedMeshVertices(dialogueText.textInfo);
        }

        _typewriterComplete = true;
        _waitingForBlobColorLeadIn = false;
        HideAdvanceHint();

        float leadIn = ApplyBlobColorsAndGetLeadIn(blob1Fill, blob1Rim, blob2Fill, blob2Rim);
        if (leadIn > 0f && isActiveAndEnabled)
            _choiceRevealRoutine = StartCoroutine(RevealChoicesAfterLeadIn(leadIn));
        else
            RevealChoicesNow();
    }

    /// <summary>Hide response rows and restore the body text raycast. Does not notify a selection.</summary>
    public void HideChoices()
    {
        StopChoiceReveal();
        _choicesInteractive = false;
        _choiceConsumed = true;
        IsShowingChoices = false;
        _onChoiceSelected = null;
        _choiceCount = 0;

        if (_choiceRoot != null)
            _choiceRoot.gameObject.SetActive(false);

        if (_hasDialogueTextRaycastCache && dialogueText != null)
            dialogueText.raycastTarget = _dialogueTextRaycastCached;
    }

    private void TrackChoiceRect()
    {
        if (_choiceRoot == null || !_choiceRoot.gameObject.activeSelf || dialogueText == null)
            return;

        RectTransform source = dialogueText.rectTransform;
        if (_choiceRoot.anchorMin == source.anchorMin &&
            _choiceRoot.anchorMax == source.anchorMax &&
            _choiceRoot.pivot == source.pivot &&
            _choiceRoot.anchoredPosition == source.anchoredPosition &&
            _choiceRoot.sizeDelta == source.sizeDelta)
            return;

        MatchChoiceRect(source, _choiceRoot);
    }

    private void Update()
    {
        if (!IsShowingChoices || !_choicesInteractive || _choiceConsumed)
            return;

        Vector2 pointer = ReadChoicePointerScreen();
        if (!_hasChoicePointerSample)
        {
            _lastChoicePointer = pointer;
            _hasChoicePointerSample = true;
            int alreadyOver = ChoiceIndexUnderPointer(pointer);
            if (alreadyOver >= 0)
                SetChoiceSelection(alreadyOver);
        }
        else if ((pointer - _lastChoicePointer).sqrMagnitude > 9f)
        {
            _lastChoicePointer = pointer;
            int under = ChoiceIndexUnderPointer(pointer);
            if (under >= 0)
                SetChoiceSelection(under);
        }

        if (Time.unscaledTime < _choiceInputUnlockedAt)
            return;

        if (Input.GetKeyDown(KeyCode.UpArrow) || Input.GetKeyDown(KeyCode.W))
            MoveChoiceSelection(-1);
        else if (Input.GetKeyDown(KeyCode.DownArrow) || Input.GetKeyDown(KeyCode.S))
            MoveChoiceSelection(1);

        if (Input.GetKeyDown(KeyCode.Alpha1) || Input.GetKeyDown(KeyCode.Keypad1))
            ConfirmChoice(0);
        else if (Input.GetKeyDown(KeyCode.Alpha2) || Input.GetKeyDown(KeyCode.Keypad2))
            ConfirmChoice(1);
        else if (Input.GetKeyDown(KeyCode.Alpha3) || Input.GetKeyDown(KeyCode.Keypad3))
            ConfirmChoice(2);
        else if (ConfirmChoiceKeyPressed())
            ConfirmChoice(_selectedChoice);
    }

    internal void NotifyChoiceHovered(int index)
    {
        if (!_choicesInteractive || _choiceConsumed) return;
        SetChoiceSelection(index);
    }

    internal void NotifyChoiceClicked(int index)
    {
        if (!_choicesInteractive || _choiceConsumed) return;
        ConfirmChoice(index);
    }

    private IEnumerator RevealChoicesAfterLeadIn(float seconds)
    {
        float t = 0f;
        while (t < seconds)
        {
            t += Time.unscaledDeltaTime;
            yield return null;
        }

        _choiceRevealRoutine = null;
        if (!IsShowingChoices) yield break;
        RevealChoicesNow();
    }

    private void RevealChoicesNow()
    {
        EnsureChoiceUi();
        if (_choiceRoot == null) return;

        if (dialogueText != null)
            MatchChoiceRect(dialogueText.rectTransform, _choiceRoot);
        _choiceRoot.SetAsLastSibling();
        _choiceRoot.gameObject.SetActive(true);

        for (int i = 0; i < MaxChoiceRows; i++)
        {
            bool show = i < _choiceCount && !string.IsNullOrWhiteSpace(_choiceOptions[i]);
            _choiceRows[i].SetOption(show ? _choiceOptions[i] : "", show, i == _selectedChoice);
        }

        _choicesInteractive = true;
        _choiceInputUnlockedAt = Time.unscaledTime + inputGraceSecondsAfterSetLine;
        _hasChoicePointerSample = false;
        LayoutRebuilder.ForceRebuildLayoutImmediate(_choiceRoot);
    }

    private void ConfirmChoice(int index)
    {
        if (!_choicesInteractive || _choiceConsumed) return;
        if (Time.unscaledTime < _choiceInputUnlockedAt) return;
        if (index < 0 || index >= _choiceCount) return;

        Action<int> callback = _onChoiceSelected;
        HideChoices();
        callback?.Invoke(index);
    }

    private void MoveChoiceSelection(int delta)
    {
        if (_choiceCount <= 0) return;
        int next = (_selectedChoice + delta) % _choiceCount;
        if (next < 0) next += _choiceCount;
        SetChoiceSelection(next);
    }

    private void SetChoiceSelection(int index)
    {
        if (_choiceCount <= 0) return;
        _selectedChoice = Mathf.Clamp(index, 0, _choiceCount - 1);
        for (int i = 0; i < MaxChoiceRows; i++)
        {
            if (_choiceRows[i] == null) continue;
            _choiceRows[i].SetSelected(i < _choiceCount && i == _selectedChoice);
        }
    }

    private bool ConfirmChoiceKeyPressed()
    {
        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter) || Input.GetKeyDown(KeyCode.Space))
            return true;

        DialogueManager manager = DialogueManager.Instance;
        if (manager == null) return false;
        KeyCode advance = manager.AdvanceKey;
        if (advance == KeyCode.None || advance == KeyCode.Space || advance == KeyCode.Return)
            return false;
        return Input.GetKeyDown(advance);
    }

    private void EnsureChoiceUi()
    {
        if (_choiceRoot != null) return;

        Transform parent = dialogueText != null
            ? dialogueText.transform.parent
            : (panelRoot != null ? panelRoot.transform : transform);

        var rootGo = new GameObject("Dialogue Choices", typeof(RectTransform));
        rootGo.hideFlags = HideFlags.DontSave;
        _choiceRoot = rootGo.GetComponent<RectTransform>();
        _choiceRoot.SetParent(parent, false);
        _choiceRoot.localScale = Vector3.one;
        if (dialogueText != null)
            MatchChoiceRect(dialogueText.rectTransform, _choiceRoot);

        var layout = rootGo.AddComponent<VerticalLayoutGroup>();
        layout.spacing = 4f;
        layout.childAlignment = TextAnchor.MiddleLeft;
        layout.childControlWidth = true;
        layout.childControlHeight = true;
        layout.childForceExpandWidth = true;
        layout.childForceExpandHeight = false;
        layout.padding = new RectOffset(0, 0, 0, 0);

        for (int i = 0; i < MaxChoiceRows; i++)
            _choiceRows[i] = CreateChoiceRow(_choiceRoot, i);

        _choiceRoot.gameObject.SetActive(false);
    }

    private DialogueChoiceRow CreateChoiceRow(RectTransform parent, int index)
    {
        var go = new GameObject(
            "Choice " + (index + 1),
            typeof(RectTransform),
            typeof(CanvasRenderer),
            typeof(Image),
            typeof(LayoutElement));
        go.hideFlags = HideFlags.DontSave;
        var rowRect = go.GetComponent<RectTransform>();
        rowRect.SetParent(parent, false);

        var layoutElement = go.GetComponent<LayoutElement>();
        layoutElement.minHeight = 58f;
        layoutElement.preferredHeight = 58f;
        layoutElement.flexibleWidth = 1f;

        var background = go.GetComponent<Image>();
        background.color = new Color(1f, 1f, 1f, 0.02f);
        background.raycastTarget = true;
        background.raycastPadding = new Vector4(0f, -3f, 0f, -3f);
        go.GetComponent<CanvasRenderer>().cullTransparentMesh = false;

        var labelGo = new GameObject("Label", typeof(RectTransform), typeof(CanvasRenderer), typeof(TextMeshProUGUI));
        labelGo.hideFlags = HideFlags.DontSave;
        var labelRect = labelGo.GetComponent<RectTransform>();
        labelRect.SetParent(rowRect, false);
        labelRect.anchorMin = Vector2.zero;
        labelRect.anchorMax = Vector2.one;
        labelRect.offsetMin = new Vector2(8f, 2f);
        labelRect.offsetMax = new Vector2(-8f, -2f);

        var label = labelGo.GetComponent<TextMeshProUGUI>();
        label.raycastTarget = false;
        label.richText = true;
        label.enableWordWrapping = false;
        label.overflowMode = TextOverflowModes.Ellipsis;
        label.alignment = TextAlignmentOptions.MidlineLeft;
        label.color = DialogueUIChoiceColors.Normal;
        label.fontSize = 44f;
        if (dialogueText != null)
        {
            if (dialogueText.font != null)
                label.font = dialogueText.font;
            if (dialogueText.fontSharedMaterial != null)
                label.fontSharedMaterial = dialogueText.fontSharedMaterial;
            label.fontSize = Mathf.Clamp(dialogueText.fontSize * 0.82f, 28f, 46f);
        }
        if (label.font == null && TMP_Settings.defaultFontAsset != null)
            label.font = TMP_Settings.defaultFontAsset;

        var row = go.AddComponent<DialogueChoiceRow>();
        row.Bind(this, index, label, background);
        return row;
    }

    private void StopChoiceReveal()
    {
        if (_choiceRevealRoutine == null) return;
        if (isActiveAndEnabled)
            StopCoroutine(_choiceRevealRoutine);
        _choiceRevealRoutine = null;
    }

    private int ChoiceIndexUnderPointer(Vector2 screen)
    {
        if (EventSystem.current == null || _choiceRoot == null) return -1;

        var pointer = new PointerEventData(EventSystem.current) { position = screen };
        _choiceRaycasts.Clear();
        EventSystem.current.RaycastAll(pointer, _choiceRaycasts);
        for (int i = 0; i < _choiceRaycasts.Count; i++)
        {
            GameObject hit = _choiceRaycasts[i].gameObject;
            if (hit == null) continue;
            DialogueChoiceRow row = hit.GetComponentInParent<DialogueChoiceRow>();
            if (row != null && row.transform.IsChildOf(_choiceRoot))
                return row.Index;
        }
        return -1;
    }

    private static Vector2 ReadChoicePointerScreen()
    {
        if (!Cursor.visible && CoreVirtualCursor.TryGetTrackedScreenPosition(out Vector2 tracked))
            return tracked;
        return Input.mousePosition;
    }

    private static void MatchChoiceRect(RectTransform source, RectTransform dest)
    {
        dest.anchorMin = source.anchorMin;
        dest.anchorMax = source.anchorMax;
        dest.pivot = source.pivot;
        dest.anchoredPosition = source.anchoredPosition;
        dest.sizeDelta = source.sizeDelta;
        dest.localRotation = Quaternion.identity;
        dest.localScale = Vector3.one;
    }
}

/// <summary>
/// One clickable response row. The virtual cursor finds this when it presses on the dialogue choice.
/// </summary>
public class DialogueChoiceRow : MonoBehaviour, IPointerEnterHandler, IPointerClickHandler
{
    private DialogueUI _owner;
    private TMP_Text _label;
    private Image _background;
    private string _option = "";
    private bool _visible = true;

    public int Index { get; private set; }

    public void Bind(DialogueUI owner, int index, TMP_Text label, Image background)
    {
        _owner = owner;
        Index = index;
        _label = label;
        _background = background;
    }

    public void SetOption(string option, bool visible, bool selected)
    {
        _option = option ?? "";
        _visible = visible;
        gameObject.SetActive(visible);
        if (visible)
            ApplyVisual(selected);
    }

    public void SetSelected(bool selected)
    {
        if (!_visible) return;
        ApplyVisual(selected);
    }

    public void OnPointerEnter(PointerEventData eventData)
    {
        _owner?.NotifyChoiceHovered(Index);
    }

    public void OnPointerClick(PointerEventData eventData)
    {
        if (eventData != null && eventData.button != PointerEventData.InputButton.Left)
            return;
        _owner?.NotifyChoiceClicked(Index);
    }

    private void ApplyVisual(bool selected)
    {
        if (_label != null)
        {
            _label.color = selected ? DialogueUIChoiceColors.Selected : DialogueUIChoiceColors.Normal;
            string mark = selected ? "<color=#9EFF3B>>" : "<color=#FFFFFF80>>";
            _label.text = mark + "</color>   " + _option;
        }

        if (_background != null)
        {
            _background.color = selected
                ? new Color(0.62f, 1f, 0.231f, 0.16f)
                : new Color(1f, 1f, 1f, 0.02f);
        }
    }
}

/// <summary>Shared row colors so the row component does not reach into DialogueUI privates.</summary>
public static class DialogueUIChoiceColors
{
    public static readonly Color Normal = new Color(1f, 1f, 1f, 0.92f);
    public static readonly Color Selected = new Color(0.62f, 1f, 0.231f, 1f);
}
