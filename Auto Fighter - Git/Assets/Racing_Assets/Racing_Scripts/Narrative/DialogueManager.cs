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

    private DialogueSequenceSO _currentSequence;
    private int _currentLineIndex;
    private readonly List<DialogueFrame> _frames = new List<DialogueFrame>(4);
    private readonly List<int> _choiceIndexMap = new List<int>(DialogueChoiceOption.MaxCount);
    private readonly List<string> _choiceLabels = new List<string>(DialogueChoiceOption.MaxCount);
    private bool _awaitingPlayerChoice;
    private bool _advanceRequested;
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

    private void OnDestroy()
    {
        ReleaseSequencePause();
        if (Instance == this)
            Instance = null;
    }

    private void Update()
    {
        if (!_isPlaying || _currentSequence == null || dialogueUI == null)
            return;
        // A click/hover that closed the previous line (or satisfied a tutorial hover) must not
        // also skip the sequence that just started this frame.
        if (Time.frameCount == _suppressAdvanceFrame)
            return;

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
                while (t < line.delayBeforeShow)
                {
                    if (!_isPlaying) yield break;
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
            }

            if (!_isPlaying) yield break;

            if (line.promptPlayerChoice)
            {
                IEnumerator choice = PlayChoiceLine(line);
                while (_isPlaying && choice.MoveNext())
                    yield return choice.Current;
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

            NotePresentedLine();

            if (line.autoAdvance)
            {
                float wait = line.autoAdvanceSeconds;
                float t = 0f;
                while (t < wait)
                {
                    if (!_isPlaying) yield break;
                    t += Time.unscaledDeltaTime;
                    yield return null;
                }
                if (!_isPlaying) yield break;
                StepTopFrame();
            }
            else
            {
                _advanceRequested = false;
                yield return null;
                while (_isPlaying && !_advanceRequested)
                    yield return null;
                if (!_isPlaying) yield break;
                _advanceRequested = false;
                StepTopFrame();
            }
        }

        if (_isPlaying)
            EndSequence();
    }

    private IEnumerator PlayChoiceLine(DialogueLineData line)
    {
        CollectPlayableChoices(line, _choiceIndexMap, _choiceLabels);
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
        DialogueBlobColorSet blob = _currentSequence.GetBlobColors(line.speakerTag);
        dialogueUI.SetChoicePrompt(
            blob.blob1FillColor,
            blob.blob1RimColor,
            blob.blob2FillColor,
            blob.blob2RimColor,
            _choiceLabels.ToArray(),
            slot => pickedSlot = slot);

        NotePresentedLine();

        while (_isPlaying && pickedSlot < 0)
            yield return null;

        _awaitingPlayerChoice = false;
        _advanceRequested = false;
        if (!_isPlaying) yield break;

        int choiceIndex = choiceMap[Mathf.Clamp(pickedSlot, 0, choiceMap.Length - 1)];
        TakeChoice(line, choiceIndex);
    }

    private static void CollectPlayableChoices(DialogueLineData line, List<int> indexMap, List<string> labels)
    {
        indexMap.Clear();
        labels.Clear();
        if (line == null || line.choices == null) return;

        int count = Mathf.Min(DialogueChoiceOption.MaxCount, line.choices.Length);
        for (int i = 0; i < count; i++)
        {
            DialogueChoiceOption choice = line.choices[i];
            if (choice == null || string.IsNullOrWhiteSpace(choice.optionText))
                continue;
            indexMap.Add(i);
            labels.Add(NarrativeTokens.Resolve(choice.optionText));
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
        _isPlaying = false;
        _awaitingPlayerChoice = false;
        _advanceRequested = false;
        _frames.Clear();
        if (_playRoutine != null)
        {
            StopCoroutine(_playRoutine);
            _playRoutine = null;
        }

        ReleaseSequencePause();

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
