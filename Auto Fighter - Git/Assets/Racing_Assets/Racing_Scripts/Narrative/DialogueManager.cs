using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Plays dialogue sequences: shows lines one by one, advances on input or auto-advance.
/// Add to a GameObject in your scene and assign the DialogueUI reference.
/// Optional: hook up NarrativeDirector to trigger sequences by story progression.
/// </summary>
public class DialogueManager : MonoBehaviour
{
    public static DialogueManager Instance { get; private set; }

    [Header("UI Reference")]
    [SerializeField] private DialogueUI dialogueUI;
    [Tooltip("Optional: when set, game/dialogue canvas show-hide is driven through here (recommended). Otherwise use Game Canvas To Enable When Sequence Ends below.")]
    [SerializeField] private UIManager_Racing uiManagerRacing;
    [Tooltip("Fallback: enable this when a sequence finishes if UIManager Racing is not set. Use so the screen isn't blank after init narrative.")]
    [SerializeField] private GameObject gameCanvasToEnableWhenSequenceEnds;

    [Header("Input")]
    [Tooltip("Key to advance to next line (when not auto-advancing).")]
    [SerializeField] private KeyCode advanceKey = KeyCode.Space;
    [Tooltip("Also advance on any mouse button or gamepad South (A/Cross).")]
    [SerializeField] private bool advanceOnClickOrSouth = true;

    [Header("Time")]
    [Tooltip("Default time scale when no dialogue is playing (restored when sequence ends).")]
    [SerializeField] private float normalTimeScale = 1f;

    private struct DialogueFrame
    {
        public DialogueLineData[] lines;
        public int index;
    }

    /// <summary>One presented line, so left/right can replay it without restarting the sequence.</summary>
    private struct ScrubFrame
    {
        public DialogueLineData[] lines;
        public int index;
    }

    private DialogueSequenceSO _currentSequence;
    private int _currentLineIndex;
    private readonly List<DialogueFrame> _frames = new List<DialogueFrame>(4);
    private readonly List<int> _choiceIndexMap = new List<int>(DialogueChoiceOption.MaxCount);
    private readonly List<string> _choiceLabels = new List<string>(DialogueChoiceOption.MaxCount);
    private readonly List<DialogueChoiceTone> _choiceTones = new List<DialogueChoiceTone>(DialogueChoiceOption.MaxCount);
    private bool _awaitingPlayerChoice;
    private bool _expelInProgress;

    /// <summary>True while a choice is kicking the player out of this save.</summary>
    public bool IsExpelling => _expelInProgress;
    private bool _advanceRequested;
    private bool _replayRequested;
    private bool _replaying;
    private readonly List<ScrubFrame[]> _lineHistory = new List<ScrubFrame[]>(16);
    private int _historyCursor = -1;
    private bool _pausedBySequence;
    private Coroutine _playRoutine;
    private bool _isPlaying;
    /// <summary>Frame PlaySequence ran. Advance input that frame already belonged to the previous line.</summary>
    private int _suppressAdvanceFrame = -1;
    private bool _hidGameCanvasForCurrentSequence;
    /// <summary>When true, EndSequence keeps the dialogue panel up so a goo iris can close over it.</summary>
    private bool _holdUiAfterComplete;
    private bool _pendingCanvasRestoreAfterHold;

    /// <summary>True while a sequence is being played.</summary>
    public bool IsPlaying => _isPlaying;

    /// <summary>True while the current line is waiting for the player to pick a response.</summary>
    public bool IsAwaitingPlayerChoice => _awaitingPlayerChoice;

    /// <summary>Key that advances a normal line. Choice prompts also confirm the highlighted response with this key.</summary>
    public KeyCode AdvanceKey => advanceKey;

    public static bool BlocksDrivingInput
    {
        get
        {
            var dialogue = Instance;
            if (dialogue == null) return false;
            if (dialogue._isPlaying && dialogue._pausedBySequence) return true;
            return Time.frameCount == dialogue._gameplayInputBlockFrame;
        }
    }

    private int _gameplayInputBlockFrame = -1;

    /// <summary>
    /// Call from <see cref="OnSequenceCompleting"/> so the dialogue panel (and its goo bubbles)
    /// stay visible until <see cref="ReleaseHeldDialogueUi"/> — used for init→skill-tree iris.
    /// </summary>
    public void RequestHoldUiUntilReleased()
    {
        _holdUiAfterComplete = true;
    }

    /// <summary>Hide held dialogue UI and restore any canvas that was deferred at sequence end.</summary>
    public void ReleaseHeldDialogueUi()
    {
        dialogueUI?.Hide();

        if (_pendingCanvasRestoreAfterHold)
        {
            if (uiManagerRacing != null)
                uiManagerRacing.SetGameCanvasVisible(true);
            else if (gameCanvasToEnableWhenSequenceEnds != null)
                gameCanvasToEnableWhenSequenceEnds.SetActive(true);
        }

        _pendingCanvasRestoreAfterHold = false;
        _holdUiAfterComplete = false;
        uiManagerRacing?.SetGameplayCanvasInputLocked(false);
    }

    /// <summary>Fired when a sequence finishes (with the sequence that finished).</summary>
    public event Action<DialogueSequenceSO> OnSequenceCompleted;

    /// <summary>
    /// Fired at the start of teardown, <b>before</b> the dialogue UI is hidden.
    /// Use this to put up a follow-up overlay (tutorial dim) so the skill tree never flashes undimmed.
    /// </summary>
    public event Action<DialogueSequenceSO> OnSequenceCompleting;

    /// <summary>Fired when a sequence begins (with the sequence that started).</summary>
    public event Action<DialogueSequenceSO> OnSequenceStarted;

    /// <summary>Fired when a line is presented (sequence + 0-based line index).</summary>
    public event Action<DialogueSequenceSO, int> OnLinePresented;

    /// <summary>0-based index of the line currently on screen while playing.</summary>
    public int CurrentLineIndex => _currentLineIndex;

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
    }

    private void OnEnable()
    {
        RacingInputReader.PromptDeviceChanged += HandlePromptDeviceChanged;
    }

    private void OnDisable()
    {
        RacingInputReader.PromptDeviceChanged -= HandlePromptDeviceChanged;
    }

    private void OnDestroy()
    {
        ReleaseSequencePause();
        RacingInputReader.PromptDeviceChanged -= HandlePromptDeviceChanged;
        if (Instance == this)
            Instance = null;
    }

    void HandlePromptDeviceChanged()
    {
        if (!_isPlaying || dialogueUI == null)
            return;

        dialogueUI.RefreshAdvanceHint();
        DialogueLineData line = GetCurrentLine();
        if (line == null)
            return;

        if (_awaitingPlayerChoice || dialogueUI.IsShowingChoices)
        {
            CollectPlayableChoices(line, _choiceIndexMap, _choiceLabels, _choiceTones);
            dialogueUI.RefreshChoiceLabels(_choiceLabels.ToArray());
            return;
        }

        if (line.promptPlayerChoice)
            return;

        dialogueUI.ReplaceResolvedSpeaker(NarrativeTokens.Resolve(line.speakerName));
        dialogueUI.ReplaceResolvedBody(NarrativeTokens.Resolve(line.text));
    }

    private void Update()
    {
        if (!_isPlaying || _currentSequence == null || dialogueUI == null)
            return;
        // A click/hover that closed the previous line (or satisfied a tutorial hover) must not
        // also skip the sequence that just started this frame.
        if (Time.frameCount == _suppressAdvanceFrame)
            return;

        if (Input.GetKeyDown(KeyCode.LeftArrow))
        {
            ScrubDialogue(-1);
            return;
        }
        if (Input.GetKeyDown(KeyCode.RightArrow))
        {
            ScrubDialogue(1);
            return;
        }

        // Choice rows own click / south / space while a response list is up.
        if (_awaitingPlayerChoice || (dialogueUI != null && dialogueUI.IsShowingChoices))
            return;

        DialogueLineData line = GetCurrentLine();
        if (line == null || line.autoAdvance || line.promptPlayerChoice)
            return; // auto-advance and choices are handled by the coroutine
        if (dialogueUI != null && !dialogueUI.CanAcceptAdvanceInput)
            return;

        if (Input.GetKeyDown(advanceKey) || (advanceOnClickOrSouth && (Input.GetMouseButtonDown(0) || Input.GetMouseButtonDown(1) || IsSouthButtonDown())))
        {
            if (dialogueUI != null && !dialogueUI.IsTypewriterComplete)
                dialogueUI.SkipTypewriter();
            else
                Advance();
        }
    }

    private static bool IsSouthButtonDown()
    {
        if (RacingInputReader.Instance != null && RacingInputReader.Instance.AnyMashDown)
            return true;
        return Input.GetKeyDown(KeyCode.JoystickButton0) || Input.GetKeyDown(KeyCode.JoystickButton1);
    }

    /// <summary>
    /// Start playing a dialogue sequence. If one is already playing, it is stopped and replaced.
    /// </summary>
    public void PlaySequence(DialogueSequenceSO sequence)
    {
        if (sequence == null || !sequence.HasLines)
        {
            if (sequence != null)
                NotifyComplete(sequence);
            return;
        }

        if (_playRoutine != null)
            StopCoroutine(_playRoutine);

        _suppressAdvanceFrame = Time.frameCount;

        // Clear any prior lock before applying visibility / lock for this sequence.
        uiManagerRacing?.SetGameplayCanvasInputLocked(false);

        _currentSequence = sequence;
        _currentLineIndex = 0;
        _frames.Clear();
        _frames.Add(new DialogueFrame { lines = sequence.lines, index = 0 });
        _lineHistory.Clear();
        _historyCursor = -1;
        _replayRequested = false;
        _replaying = false;
        _awaitingPlayerChoice = false;
        _advanceRequested = false;
        _isPlaying = true;
        _hidGameCanvasForCurrentSequence = false;

        // Hard pause so slow-mo requests cannot put the race back in motion under the box.
        if (sequence.pauseGameWhilePlaying)
            HoldSequencePause();
        else
            ReleaseSequencePause();

        dialogueUI?.Show();
        if (dialogueUI != null)
            dialogueUI.SetSequenceCaption(sequence != null ? sequence.name : "");

        // Per-sequence option: keep game canvas visible for skill-tree/tutorial dialogue.
        // In-run pickups must NOT pull up the skill tree over the track.
        bool keepCanvasVisible = sequence.keepGameCanvasVisibleWhilePlaying;
        var gm = GameManager_Racing.Instance;
        if (gm != null && gm.ProgressState == GameManager_Racing.GameProgressState.InRun)
            keepCanvasVisible = false;

        if (!keepCanvasVisible)
        {
            _hidGameCanvasForCurrentSequence = true;
            if (uiManagerRacing != null)
                uiManagerRacing.SetGameCanvasVisible(false);
            else if (gameCanvasToEnableWhenSequenceEnds != null)
                gameCanvasToEnableWhenSequenceEnds.SetActive(false);
        }
        else if (uiManagerRacing != null)
        {
            // Skill tree / HUD dialogue overlay (e.g. Init_SkillTree right after the intro): make sure the
            // game canvas (= skill tree) is actually shown behind the dialogue so it's visible while this
            // sequence talks about it, instead of relying on an earlier caller having already enabled it.
            uiManagerRacing.SetGameCanvasVisible(true);
            // Then block buttons & controller Submit; mouse still moves; dialogue handles advance.
            uiManagerRacing.SetGameplayCanvasInputLocked(true);
        }
        else if (gameCanvasToEnableWhenSequenceEnds != null)
        {
            // Fallback (no UIManager_Racing): ensure the game canvas is visible behind the overlay dialogue.
            gameCanvasToEnableWhenSequenceEnds.SetActive(true);
        }

        // After Show() so listeners (e.g. cost spotlight) can hide the dialogue dim without Show() restoring it.
        OnSequenceStarted?.Invoke(sequence);

        _playRoutine = StartCoroutine(PlaySequenceRoutine());
    }

    private IEnumerator PlaySequenceRoutine()
    {
        while (_isPlaying && _frames.Count > 0)
        {
            DialogueFrame frame = _frames[_frames.Count - 1];
            if (frame.lines == null || frame.index >= frame.lines.Length)
            {
                _frames.RemoveAt(_frames.Count - 1);
                continue;
            }

            DialogueLineData line = frame.lines[frame.index];
            if (line == null)
            {
                StepTopFrame();
                continue;
            }

            if (line.delayBeforeShow > 0f)
            {
                float t = 0f;
                while (t < line.delayBeforeShow && !_replayRequested && !_advanceRequested)
                {
                    if (!_isPlaying) yield break;
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
            }

            if (!_isPlaying) yield break;
            if (ConsumeReplay())
                continue;
            // Right during the lead-in shows this line instead of jumping past it.
            _advanceRequested = false;

            if (line.promptPlayerChoice)
            {
                IEnumerator choice = PlayChoiceLine(line);
                while (_isPlaying && choice.MoveNext())
                    yield return choice.Current;
                if (ConsumeReplay())
                    continue;
                continue;
            }

            string resolvedSpeaker = NarrativeTokens.Resolve(line.speakerName);
            string resolvedText = NarrativeTokens.Resolve(line.text);
            DialogueBlobColorSet blob = _currentSequence.GetBlobColors(line.speakerTag);
            dialogueUI?.SetLine(
                resolvedSpeaker,
                resolvedText,
                line.portrait,
                blob.blob1FillColor,
                blob.blob1RimColor,
                blob.blob2FillColor,
                blob.blob2RimColor);

            RecordPresentedLine();
            NotePresentedLine();

            if (line.autoAdvance)
            {
                float wait = line.autoAdvanceSeconds;
                float t = 0f;
                while (t < wait && !_replayRequested && !_advanceRequested)
                {
                    if (!_isPlaying) yield break;
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (!_isPlaying) yield break;
                if (ConsumeReplay())
                    continue;
                _advanceRequested = false;
                StepTopFrame();
            }
            else
            {
                _advanceRequested = false;
                yield return null;
                while (_isPlaying && !_advanceRequested && !_replayRequested)
                    yield return null;
                if (!_isPlaying) yield break;
                if (ConsumeReplay())
                    continue;
                _advanceRequested = false;
                StepTopFrame();
            }
        }

        if (_isPlaying)
            EndSequence();
    }

    private IEnumerator PlayChoiceLine(DialogueLineData line)
    {
        CollectPlayableChoices(line, _choiceIndexMap, _choiceLabels, _choiceTones);
        if (_choiceLabels.Count == 0)
        {
            Debug.LogWarning(
                $"[DialogueManager] '{_currentSequence.name}' has a player choice with no option text. Skipping it.");
            StepTopFrame();
            yield break;
        }

        _advanceRequested = false;
        _awaitingPlayerChoice = true;

        if (dialogueUI == null)
        {
            _awaitingPlayerChoice = false;
            StepTopFrame();
            yield break;
        }

        int pickedSlot = -1;
        int[] choiceMap = _choiceIndexMap.ToArray();
        DialogueChoiceTone openingTone = _choiceTones.Count > 0 ? _choiceTones[0] : DialogueChoiceTone.Neutral;
        DialogueBlobColorSet blob = _currentSequence.GetChoiceColors(openingTone);
        dialogueUI.SetChoicePrompt(
            blob.blob1FillColor,
            blob.blob1RimColor,
            blob.blob2FillColor,
            blob.blob2RimColor,
            _choiceLabels.ToArray(),
            _choiceTones.ToArray(),
            _currentSequence.GetChoiceColors(DialogueChoiceTone.Positive),
            _currentSequence.GetChoiceColors(DialogueChoiceTone.Negative),
            _currentSequence.GetChoiceColors(DialogueChoiceTone.Neutral),
            slot => pickedSlot = slot);

        RecordPresentedLine();
        NotePresentedLine();

        while (_isPlaying && pickedSlot < 0 && !_replayRequested && !_advanceRequested)
            yield return null;

        _awaitingPlayerChoice = false;
        if (!_isPlaying) yield break;
        if (_replayRequested)
            yield break;
        if (_advanceRequested)
        {
            _advanceRequested = false;
            dialogueUI?.HideChoices();
            StepTopFrame();
            yield break;
        }
        _advanceRequested = false;

        int choiceIndex = choiceMap[Mathf.Clamp(pickedSlot, 0, choiceMap.Length - 1)];
        TakeChoice(line, choiceIndex);
    }

    private static void CollectPlayableChoices(
        DialogueLineData line,
        List<int> indexMap,
        List<string> labels,
        List<DialogueChoiceTone> tones)
    {
        indexMap.Clear();
        labels.Clear();
        if (tones != null) tones.Clear();
        if (line == null || line.choices == null) return;

        int count = Mathf.Min(DialogueChoiceOption.MaxCount, line.choices.Length);
        for (int i = 0; i < count; i++)
        {
            DialogueChoiceOption choice = line.choices[i];
            if (choice == null || string.IsNullOrWhiteSpace(choice.optionText))
                continue;
            indexMap.Add(i);
            labels.Add(NarrativeTokens.Resolve(choice.optionText));
            if (tones != null)
                tones.Add(choice.tone);
        }
    }

    private void TakeChoice(DialogueLineData line, int choiceIndex)
    {
        if (line.choices == null || choiceIndex < 0 || choiceIndex >= line.choices.Length)
        {
            StepTopFrame();
            return;
        }

        DialogueChoiceOption choice = line.choices[choiceIndex];
        if (choice == null)
        {
            StepTopFrame();
            return;
        }

        if (!string.IsNullOrEmpty(choice.setStoryFlagOnPick))
            NarrativeDirector.SetStoryFlag(choice.setStoryFlagOnPick);

        if (choice.expelPlayerOnPick)
        {
            _expelInProgress = true;
            _frames.Clear();
            RectTransform shakeRoot = dialogueUI != null ? dialogueUI.OverlayHost : null;
            GooIrisScreenTransition.EnsureExists().BeginExpulsionToMainMenu(shakeRoot);
            return;
        }

        DialogueLineData[] follow = choice.followUpLines;
        bool hasFollow = follow != null && follow.Length > 0;

        if (choice.endConversationAfter)
        {
            _frames.Clear();
            if (hasFollow)
                _frames.Add(new DialogueFrame { lines = follow, index = 0 });
            return;
        }

        StepTopFrame();
        if (hasFollow)
            _frames.Add(new DialogueFrame { lines = follow, index = 0 });
    }

    /// <summary>Left replays the previous line. Right replays the next one, or steps the live sequence.</summary>
    private void ScrubDialogue(int direction)
    {
        if (!_isPlaying || _expelInProgress || direction == 0)
            return;

        if (direction < 0)
        {
            if (_historyCursor <= 0)
                return;
            _historyCursor--;
            RestoreHistory(_historyCursor);
            BeginReplay();
            return;
        }

        if (_historyCursor >= 0 && _historyCursor < _lineHistory.Count - 1)
        {
            _historyCursor++;
            RestoreHistory(_historyCursor);
            BeginReplay();
            return;
        }

        _advanceRequested = true;
        if (_awaitingPlayerChoice)
        {
            _awaitingPlayerChoice = false;
            dialogueUI?.HideChoices();
        }
    }

    private void BeginReplay()
    {
        _replaying = true;
        _replayRequested = true;
        _advanceRequested = false;
        _awaitingPlayerChoice = false;
        dialogueUI?.HideChoices();
    }

    private bool ConsumeReplay()
    {
        if (!_replayRequested)
            return false;
        _replayRequested = false;
        return true;
    }

    private void RecordPresentedLine()
    {
        if (_replaying)
        {
            _replaying = false;
            return;
        }

        if (_historyCursor >= 0 && _historyCursor < _lineHistory.Count - 1)
            _lineHistory.RemoveRange(_historyCursor + 1, _lineHistory.Count - (_historyCursor + 1));

        var copy = new ScrubFrame[_frames.Count];
        for (int i = 0; i < _frames.Count; i++)
            copy[i] = new ScrubFrame { lines = _frames[i].lines, index = _frames[i].index };
        _lineHistory.Add(copy);
        _historyCursor = _lineHistory.Count - 1;
    }

    private void RestoreHistory(int cursor)
    {
        ScrubFrame[] copy = _lineHistory[cursor];
        _frames.Clear();
        for (int i = 0; i < copy.Length; i++)
            _frames.Add(new DialogueFrame { lines = copy[i].lines, index = copy[i].index });
    }

    private void StepTopFrame()
    {
        if (_frames.Count == 0) return;
        int top = _frames.Count - 1;
        DialogueFrame frame = _frames[top];
        frame.index++;
        _frames[top] = frame;
    }

    private void NotePresentedLine()
    {
        if (_frames.Count == 1)
            _currentLineIndex = _frames[0].index;

        try { OnLinePresented?.Invoke(_currentSequence, _currentLineIndex); }
        catch { /* ignore listener errors */ }
    }

    private DialogueLineData GetCurrentLine()
    {
        if (_frames.Count == 0) return null;
        DialogueFrame frame = _frames[_frames.Count - 1];
        if (frame.lines == null || frame.index < 0 || frame.index >= frame.lines.Length)
            return null;
        return frame.lines[frame.index];
    }

    /// <summary>Advance to the next line. Ignored while a player choice is on screen.</summary>
    public void Advance()
    {
        if (!_isPlaying || _currentSequence == null || _awaitingPlayerChoice)
            return;
        if (dialogueUI != null && dialogueUI.IsShowingChoices)
            return;

        _advanceRequested = true;
    }

    private void EndSequence()
    {
        if (_expelInProgress)
        {
            _isPlaying = false;
            _awaitingPlayerChoice = false;
            _advanceRequested = false;
            _frames.Clear();
            if (_playRoutine != null)
            {
                StopCoroutine(_playRoutine);
                _playRoutine = null;
            }
            return;
        }

        _isPlaying = false;
        _awaitingPlayerChoice = false;
        _advanceRequested = false;
        _frames.Clear();
        if (_playRoutine != null)
        {
            StopCoroutine(_playRoutine);
            _playRoutine = null;
        }

        DialogueSequenceSO completed = _currentSequence;
        _currentSequence = null;
        _currentLineIndex = 0;

        // Let tutorial / overlays (and init→skill-tree iris hold) run WHILE dialogue is still up.
        if (completed != null)
            OnSequenceCompleting?.Invoke(completed);

        // Hovering Max Fuel (or another listener) can start the next sequence inside the callback
        // above. Do not hide that line or unlock Play out from under it.
        if (_isPlaying && _currentSequence != null)
        {
            FinishSequenceBookkeeping(completed);
            return;
        }

        // A line over the RUN card fades out before the card, the camera, and the clock resume.
        if (RunStartIntroUI.IsCardShowing && !_holdUiAfterComplete && dialogueUI != null)
        {
            bool hidCanvas = _hidGameCanvasForCurrentSequence;
            _hidGameCanvasForCurrentSequence = false;
            dialogueUI.PlayDismiss(() => FinishDismissedRunCardSequence(completed, hidCanvas));
            return;
        }

        ReleaseSequencePause();

        if (_holdUiAfterComplete)
        {
            // Keep last line + goo bubbles on screen for the iris close; canvas restore waits too.
            _pendingCanvasRestoreAfterHold = _hidGameCanvasForCurrentSequence;
            _hidGameCanvasForCurrentSequence = false;
        }
        else
        {
            dialogueUI?.Hide();

            if (_hidGameCanvasForCurrentSequence)
            {
                if (uiManagerRacing != null)
                    uiManagerRacing.SetGameCanvasVisible(true);
                else if (gameCanvasToEnableWhenSequenceEnds != null)
                    gameCanvasToEnableWhenSequenceEnds.SetActive(true);
            }
            _hidGameCanvasForCurrentSequence = false;
            uiManagerRacing?.SetGameplayCanvasInputLocked(false);
        }

        FinishSequenceBookkeeping(completed);
    }

    private void FinishDismissedRunCardSequence(DialogueSequenceSO completed, bool hidCanvas)
    {
        ReleaseSequencePause();
        dialogueUI?.Hide();

        if (hidCanvas)
        {
            if (uiManagerRacing != null)
                uiManagerRacing.SetGameCanvasVisible(true);
            else if (gameCanvasToEnableWhenSequenceEnds != null)
                gameCanvasToEnableWhenSequenceEnds.SetActive(true);
        }

        uiManagerRacing?.SetGameplayCanvasInputLocked(false);
        FinishSequenceBookkeeping(completed);
    }

    private void FinishSequenceBookkeeping(DialogueSequenceSO completed)
    {
        if (completed != null && !string.IsNullOrEmpty(completed.setStoryFlagOnComplete))
        {
            NarrativeDirector.SetStoryFlag(completed.setStoryFlagOnComplete);
            Debug.Log(
                $"[DialogueManager] Sequence '{completed.name}' complete — story flag " +
                $"'{completed.setStoryFlagOnComplete}' set.");
        }

        if (completed != null)
            OnSequenceCompleted?.Invoke(completed);
    }

    private void HoldSequencePause()
    {
        if (_pausedBySequence) return;
        _pausedBySequence = true;
        TimeScaleHub.BeginPause(this);
    }

    private void ReleaseSequencePause()
    {
        if (!_pausedBySequence) return;
        _pausedBySequence = false;
        _gameplayInputBlockFrame = Time.frameCount;
        TimeScaleHub.EndPause(this);
    }

    private void NotifyComplete(DialogueSequenceSO sequence)
    {
        OnSequenceCompleted?.Invoke(sequence);
    }

    /// <summary>Stop current dialogue and restore time scale without firing OnSequenceCompleted.</summary>
    public void ForceStop()
    {
        if (!_isPlaying)
            return;
        if (_currentSequence != null && _currentSequence.pauseGameWhilePlaying)
            ReleaseSequencePause();
        _isPlaying = false;
        _awaitingPlayerChoice = false;
        _advanceRequested = false;
        _frames.Clear();
        _currentSequence = null;
        _currentLineIndex = 0;
        if (_playRoutine != null)
        {
            StopCoroutine(_playRoutine);
            _playRoutine = null;
        }
        dialogueUI?.Hide();

        if (_hidGameCanvasForCurrentSequence)
        {
            if (uiManagerRacing != null)
                uiManagerRacing.SetGameCanvasVisible(true);
            else if (gameCanvasToEnableWhenSequenceEnds != null)
                gameCanvasToEnableWhenSequenceEnds.SetActive(true);
        }
        _hidGameCanvasForCurrentSequence = false;

        uiManagerRacing?.SetGameplayCanvasInputLocked(false);
    }
}
