using System.Collections;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Fade-in for the dialogue box, and the small sequence name in the bottom-right corner.
/// A loading iris skips the fade so the box is already up when the goo opens.
/// </summary>
public partial class DialogueUI
{
    const float DialogueRiseDistance = 156f;
    const float DialogueFadeSeconds = 1.15f;
    /// <summary>Words stay hidden until the box has nearly finished rising.</summary>
    const float DialogueWordsStart = 0.88f;

    struct RisePiece
    {
        public RectTransform rect;
        public Vector2 rest;
        public CanvasGroup group;
        public bool words;
    }

    readonly List<RisePiece> _risePieces = new List<RisePiece>(6);
    bool _riseRestCaptured;
    bool _presentationReady;
    bool _typewriterDeferred;
    bool _wordsReleased;
    float _fadeT = 1f;
    Coroutine _presentRoutine;
    Coroutine _dismissRoutine;
    System.Action _dismissDone;

    /// <summary>True while a run-card line is sinking back off the screen.</summary>
    public static bool IsAnyDismissing { get; private set; }
    TMP_Text _sequenceCaption;
    float _authoredDimAlpha = 0.95686275f;
    bool _dimAlphaCached;

    public void SetSequenceCaption(string sequenceName)
    {
        EnsureSequenceCaption();
        if (_sequenceCaption != null)
            _sequenceCaption.text = sequenceName ?? "";
    }

    public void RefreshAdvanceHint()
    {
        if (advanceHintText == null)
            return;
        string raw = advanceHintString ?? "";
        advanceHintText.text = NarrativeTokens.Resolve(raw);
    }

    /// <summary>
    /// Swap the body after a control change. A finished line stays finished.
    /// A line still revealing starts its roll again on the new words.
    /// </summary>
    public void ReplaceResolvedBody(string text)
    {
        if (dialogueText == null)
            return;

        bool wasComplete = _typewriterComplete && !_waitingForBlobColorLeadIn;
        if (_typewriterRoutine != null)
        {
            StopCoroutine(_typewriterRoutine);
            _typewriterRoutine = null;
        }
        if (!wasComplete && _blobColorLeadInRoutine != null)
        {
            StopCoroutine(_blobColorLeadInRoutine);
            _blobColorLeadInRoutine = null;
            _waitingForBlobColorLeadIn = false;
        }

        dialogueText.text = text ?? "";
        dialogueText.maxVisibleCharacters = int.MaxValue;
        dialogueText.ForceMeshUpdate(true, true);
        TMPEffectCoordinator.ClearUnusedMeshVertices(dialogueText.textInfo);

        if (useTypewriterEffect && !wasComplete)
        {
            _typewriterComplete = false;
            _visibleCharacterCount = 0;
            BuildPerCharacterTimingTables();
            HideAdvanceHint();
            StartTypewriterWhenPresented();
            return;
        }

        _visibleCharacterCount = int.MaxValue;
        _typewriterComplete = true;
        RefreshAdvanceHint();
    }

    public void ReplaceResolvedSpeaker(string speaker)
    {
        if (speakerText == null)
            return;
        string next = speaker ?? "";
        if (speakerText.text != next)
            speakerText.text = next;
    }

    void CacheAuthoredDimAlpha()
    {
        if (_dimAlphaCached)
            return;
        EnsureScreenDimImage();
        if (screenDimImage != null && screenDimImage.color.a >= 0.5f)
            _authoredDimAlpha = screenDimImage.color.a;
        _dimAlphaCached = true;
    }

    void BeginPresentation()
    {
        CacheAuthoredDimAlpha();
        if (_presentationReady || _presentRoutine != null)
            return;

        EnsureRisePieces();
        bool snap = DialogueShouldAlreadyBeReady();
        if (snap || DialogueFadeSeconds <= 0f)
        {
            ApplyPresentation(1f);
            _presentationReady = true;
            return;
        }

        _wordsReleased = false;
        _fadeT = 0f;
        ApplyPresentation(0f);
        _presentRoutine = StartCoroutine(PresentationFade());
    }

    /// <summary>
    /// Sink the box and clear the dim, then run <paramref name="onComplete"/>.
    /// The run card stays frozen until this finishes.
    /// </summary>
    public void PlayDismiss(System.Action onComplete)
    {
        if (_dismissRoutine != null)
            StopCoroutine(_dismissRoutine);
        _dismissDone = onComplete;
        IsAnyDismissing = true;
        _dismissRoutine = StartCoroutine(DismissFade());
    }

    IEnumerator DismissFade()
    {
        float from = Mathf.Clamp01(_fadeT);
        const float seconds = 0.8f;
        float t = 0f;
        while (t < seconds)
        {
            t += Time.unscaledDeltaTime;
            float u = Mathf.SmoothStep(0f, 1f, Mathf.Clamp01(t / seconds));
            ApplyPresentation(Mathf.Lerp(from, 0f, u));
            yield return null;
        }

        ApplyPresentation(0f);
        _dismissRoutine = null;
        IsAnyDismissing = false;
        System.Action done = _dismissDone;
        _dismissDone = null;
        done?.Invoke();
    }

    void CancelPresentation()
    {
        if (_presentRoutine != null)
        {
            StopCoroutine(_presentRoutine);
            _presentRoutine = null;
        }
        if (_dismissRoutine != null)
        {
            StopCoroutine(_dismissRoutine);
            _dismissRoutine = null;
            IsAnyDismissing = false;
            _dismissDone = null;
        }
        if (_riseRestCaptured && _fadeT > 0.01f)
            ApplyPresentation(1f);
        _presentationReady = false;
        _typewriterDeferred = false;
        _wordsReleased = false;
        _fadeT = 1f;
        if (_sequenceCaption != null)
            _sequenceCaption.text = "";
    }

    IEnumerator PresentationFade()
    {
        float t = 0f;
        while (t < DialogueFadeSeconds)
        {
            t += Time.unscaledDeltaTime;
            float u = Mathf.Clamp01(t / DialogueFadeSeconds);
            ApplyPresentation(u);
            if (!_wordsReleased && u >= DialogueWordsStart)
                FlushDeferredTypewriter();
            yield return null;
        }

        ApplyPresentation(1f);
        _presentRoutine = null;
        _presentationReady = true;
        FlushDeferredTypewriter();
    }

    /// <summary>True once the box has finished rising. Clicks during the fade do not advance.</summary>
    public bool IsPresentationSettled => _presentationReady && _presentRoutine == null;

    bool WordsStillHeld()
    {
        return _presentRoutine != null && _fadeT < DialogueWordsStart;
    }

    void StartTypewriterWhenPresented()
    {
        if (WordsStillHeld())
        {
            _typewriterDeferred = true;
            return;
        }

        _typewriterDeferred = false;
        if (_typewriterRoutine != null)
            return;
        _typewriterRoutine = StartCoroutine(TypewriterRevealRoutine());
    }

    void FlushDeferredTypewriter()
    {
        _wordsReleased = true;
        if (!_typewriterDeferred)
            return;
        _typewriterDeferred = false;
        if (!useTypewriterEffect || _typewriterComplete || _waitingForBlobColorLeadIn || _typewriterRoutine != null)
            return;
        _typewriterRoutine = StartCoroutine(TypewriterRevealRoutine());
    }

    void ApplyPresentation(float t)
    {
        _fadeT = Mathf.Clamp01(t);
        float eased = Mathf.SmoothStep(0f, 1f, _fadeT);
        float wordT = _fadeT < DialogueWordsStart
            ? 0f
            : Mathf.SmoothStep(0f, 1f, (_fadeT - DialogueWordsStart) / (1f - DialogueWordsStart));
        float drop = DialogueRiseDistance * (1f - eased);
        for (int i = 0; i < _risePieces.Count; i++)
        {
            RisePiece piece = _risePieces[i];
            if (piece.rect == null)
                continue;
            piece.rect.anchoredPosition = piece.rest + new Vector2(0f, -drop);
            if (piece.group != null)
                piece.group.alpha = piece.words ? wordT : eased;
        }

        if (_choiceRoot != null)
        {
            CanvasGroup choiceGroup = _choiceRoot.GetComponent<CanvasGroup>();
            if (choiceGroup == null)
            {
                choiceGroup = _choiceRoot.gameObject.AddComponent<CanvasGroup>();
                choiceGroup.interactable = true;
                choiceGroup.blocksRaycasts = true;
            }
            choiceGroup.alpha = wordT;
        }

        if (screenDimImage == null || TutorialUIHighlightCoach.ShouldSuppressDialogueScreenDim)
            return;

        screenDimImage.enabled = true;
        Color color = screenDimImage.color;
        color.a = _authoredDimAlpha * eased;
        screenDimImage.color = color;
    }

    void EnsureRisePieces()
    {
        if (_riseRestCaptured)
            return;

        _risePieces.Clear();
        AddRisePiece(FindChildRect("Dialogue Box"), false);
        if (speakerText != null)
            AddRisePiece(speakerText.rectTransform, true);
        if (dialogueText != null)
            AddRisePiece(dialogueText.rectTransform, true);
        if (advanceHintText != null)
            AddRisePiece(advanceHintText.rectTransform, true);
        if (advanceHintObject != null)
            AddRisePiece(advanceHintObject.transform as RectTransform, true);
        EnsureSequenceCaption();
        if (_sequenceCaption != null)
            AddRisePiece(_sequenceCaption.rectTransform, true);
        _riseRestCaptured = true;
    }

    void AddRisePiece(RectTransform rect, bool words)
    {
        if (rect == null)
            return;
        for (int i = 0; i < _risePieces.Count; i++)
        {
            if (_risePieces[i].rect == rect)
                return;
        }

        var group = rect.GetComponent<CanvasGroup>();
        if (group == null)
        {
            group = rect.gameObject.AddComponent<CanvasGroup>();
            group.interactable = false;
            group.blocksRaycasts = false;
        }

        _risePieces.Add(new RisePiece
        {
            rect = rect,
            rest = rect.anchoredPosition,
            group = group,
            words = words
        });
    }

    RectTransform FindChildRect(string childName)
    {
        Transform root = panelRoot != null ? panelRoot.transform : transform;
        var rects = root.GetComponentsInChildren<RectTransform>(true);
        for (int i = 0; i < rects.Length; i++)
        {
            if (rects[i] != null && rects[i].name == childName)
                return rects[i];
        }
        return null;
    }

    void EnsureSequenceCaption()
    {
        if (_sequenceCaption != null)
            return;

        var go = new GameObject("Dialogue Sequence Caption", typeof(RectTransform));
        var rect = go.GetComponent<RectTransform>();
        Transform parent = panelRoot != null ? panelRoot.transform : transform;
        rect.SetParent(parent, false);
        rect.anchorMin = new Vector2(1f, 0f);
        rect.anchorMax = new Vector2(1f, 0f);
        rect.pivot = new Vector2(1f, 0f);
        rect.sizeDelta = new Vector2(520f, 28f);
        rect.anchoredPosition = new Vector2(-28f, 14f);
        rect.SetAsLastSibling();

        var tmp = go.AddComponent<TextMeshProUGUI>();
        if (dialogueText != null && dialogueText.font != null)
        {
            tmp.font = dialogueText.font;
            tmp.fontSharedMaterial = dialogueText.fontSharedMaterial;
        }
        tmp.fontSize = 15f;
        tmp.fontStyle = FontStyles.Normal;
        tmp.color = new Color(1f, 1f, 1f, 0.55f);
        tmp.alignment = TextAlignmentOptions.BottomRight;
        tmp.enableWordWrapping = false;
        tmp.overflowMode = TextOverflowModes.Ellipsis;
        tmp.raycastTarget = false;
        tmp.text = "";
        _sequenceCaption = tmp;
    }

    /// <summary>
    /// True only while a load iris is covering the screen. Void-wall creep while driving
    /// stays visually active without sealing, so those lines still fade in.
    /// </summary>
    static bool DialogueShouldAlreadyBeReady()
    {
        if (GooIrisScreenTransition.PendingOpenAfterSceneLoad)
            return true;
        GooIrisScreenTransition iris = GooIrisScreenTransition.Instance;
        return iris != null && (iris.IsSealed || iris.IsBlockingScreen());
    }
}
