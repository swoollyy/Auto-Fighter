using System;
using System.Collections.Generic;
using AutoFighter.Core;
using UnityEngine;

/// <summary>
/// Tracks story progression (flags, run count, etc.) and can trigger dialogue sequences
/// when conditions are met (e.g. first run, after N runs, when a flag is set).
/// Optional: add to a GameObject in the scene, or call static methods from GameManager.
/// </summary>
public class NarrativeDirector : MonoBehaviour
{
    public static NarrativeDirector Instance { get; private set; }

    [Header("Story progression config (optional)")]
    [Tooltip("Dialogue to play when a condition is first met. Add entries in order of priority (first match wins).")]
    [SerializeField] private NarrativeTriggerEntry[] triggerEntries = new NarrativeTriggerEntry[0];

    [Header("First Max Fuel purchase")]
    [Tooltip("Played once the first time the player buys Max Fuel (level 1).")]
    [SerializeField] private DialogueSequenceSO maxFuelPurchasedDialogue;

    [Tooltip("Story flag set when the Max Fuel purchase dialogue starts (prevents re-play).")]
    [SerializeField] private string maxFuelPurchasedFlag = "tutorial_maxfuel_purchased";

    [Tooltip("Skill that counts as the 'first upgrade' for the purchase dialogue.")]
    [SerializeField] private SkillType firstUpgradeSkill = SkillType.MaxFuel_Add;

    [Header("Help Patrons")]
    [Tooltip("Played on the track when the player collects The Taskmaster.")]
    [SerializeField] private DialogueSequenceSO taskmasterIntroDialogue;

    [Tooltip("Played once on the skill tree after collecting The Taskmaster. Explains quests / inventory.")]
    [SerializeField] private DialogueSequenceSO taskmasterSkillTreeDialogue;

    [Tooltip("Played right after the Taskmaster garage line. The Quests button spotlight starts when this ends.")]
    [SerializeField] private DialogueSequenceSO questMenuIntroDialogue;

    [Header("Quest equip tutorials")]
    [Tooltip("Played when the Forcefield unlock node is purchased. Highlight steps chain off this.")]
    [SerializeField] private DialogueSequenceSO forcefieldPurchasedDialogue;
    [Tooltip("Played when the Grapple Hook unlock node is purchased.")]
    [SerializeField] private DialogueSequenceSO grapplePurchasedDialogue;
    [Tooltip("Played once when Coin Compadre Unlock is purchased.")]
    [SerializeField] private DialogueSequenceSO coinCompadreDialogue;

    [Header("In-run ability tutorials")]
    [SerializeField] private DialogueSequenceSO driftRunDialogue;
    [SerializeField] private DialogueSequenceSO grappleRunDialogue;
    [SerializeField] private DialogueSequenceSO forcefieldRunDialogue;
    [Tooltip("How close an obstacle has to be before the forcefield pause.")]
    [SerializeField, Min(2f)] private float forcefieldTeachRange = 12f;

    [Header("Debug")]
    [SerializeField] private bool logTriggerChecks;

    /// <summary>On-track pickup sequence (inspector).</summary>
    public DialogueSequenceSO TaskmasterIntroDialogue => taskmasterIntroDialogue;
    /// <summary>Garage sequence after collecting The Taskmaster (inspector).</summary>
    public DialogueSequenceSO TaskmasterSkillTreeDialogue => taskmasterSkillTreeDialogue;

    private static readonly HashSet<string> StoryFlags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    private static int _totalRunsCompleted;
    private bool _pendingMaxFuelPurchaseDialogue;
    private DialogueSequenceSO _pendingPurchaseDialogue;
    private string _pendingPurchaseFlag;
    private bool _subscribedToDialogue;
    private bool _dayCardFinishedThisRun;
    private static readonly Collider[] TeachOverlap = new Collider[32];

    public const string DriftRunTutorialFlag = "drift_run_tutorial_shown";
    public const string GrappleRunTutorialFlag = "grapple_run_tutorial_shown";
    public const string ForcefieldRunTutorialFlag = "forcefield_run_tutorial_shown";
    public const string ForcefieldBoughtFlag = "quest_forcefield_bought";
    public const string GrappleBoughtFlag = "quest_grapple_bought";
    public const string CoinCompadreExplainedFlag = "coin_compadre_explained";
    public const string QuestsMenuIntroFlag = "quests_menu_intro_shown";
    public const string InventoryGuideDoneFlag = "inventory_guide_done";
    private const string PrefsMenuGuidesShown = "Narrative_MenuGuidesShown";

    public const string Trial1CompleteFlag = "trial1_complete";
    public const string Trial1CompleteShownFlag = "trial1_complete_shown";
    private const string PrefsPendingTrial1Key = "Narrative_PendingTrial1Complete";

    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    private static void ResetStaticsForPlayMode()
    {
        StoryFlags.Clear();
        _totalRunsCompleted = 0;
        PlayerPrefs.DeleteKey(PrefsPendingTrial1Key);
        ClearMenuGuidePrefs();
    }

    private void Awake()
    {
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }
        Instance = this;
        if (taskmasterIntroDialogue == null)
            taskmasterIntroDialogue = Resources.Load<DialogueSequenceSO>(HelpPatronProgress.TaskmasterIntroResourcePath);
        HelpPatronProgress.RegisterIntroSequence(taskmasterIntroDialogue);
        HelpPatronProgress.RegisterSkillTreeSequence(taskmasterSkillTreeDialogue);
        EnsureTaskmasterTriggerPresent();
    }

    private void OnDestroy()
    {
        UnsubscribeDialogue();
        if (Instance == this)
            Instance = null;
    }
    
    private void Start()
    {
        SubscribeDialogue();
        ApplyOpeningNarrativeSkipFromProgress();
        ApplyMenuGuideSkipFromPrefs();
        HelpPatronProgress.PrepareForTriggerCheck();
        // Same as CanAfford Max Fuel: play on Start while the results-return goo is still
        // sealed. GameManager / iris failsafe then opens onto the line.
        CheckTriggers();
    }

    private void Update()
    {
        if (!_subscribedToDialogue)
            SubscribeDialogue();
        TickRunAbilityTutorials();
    }

    /// <summary>
    /// Make the Taskmaster skill-tree sequence show up in the same trigger list as other garage lines.
    /// </summary>
    private void EnsureTaskmasterTriggerPresent()
    {
        if (taskmasterSkillTreeDialogue == null) return;

        for (int i = 0; i < triggerEntries.Length; i++)
        {
            if (triggerEntries[i] != null && triggerEntries[i].sequence == taskmasterSkillTreeDialogue)
                return;
        }

        var extra = new NarrativeTriggerEntry
        {
            sequence = taskmasterSkillTreeDialogue,
            playOnce = true,
            flagWhenPlayed = HelpPatronProgress.TaskmasterSkillTreeShownFlag,
            condition = new NarrativeTriggerCondition
            {
                type = NarrativeTriggerCondition.TriggerType.HasStoryFlag,
                storyFlag = HelpPatronProgress.TaskmasterCollectedFlag
            }
        };

        var list = new List<NarrativeTriggerEntry>(triggerEntries.Length + 1);
        list.Add(extra);
        list.AddRange(triggerEntries);
        triggerEntries = list.ToArray();
    }

    private void SubscribeDialogue()
    {
        if (_subscribedToDialogue) return;
        if (DialogueManager.Instance == null) return;
        DialogueManager.Instance.OnSequenceCompleted += HandleDialogueSequenceCompleted;
        DialogueManager.Instance.OnSequenceCompleting += HandleDialogueSequenceCompleting;
        _subscribedToDialogue = true;
    }

    private void UnsubscribeDialogue()
    {
        if (!_subscribedToDialogue) return;
        if (DialogueManager.Instance != null)
        {
            DialogueManager.Instance.OnSequenceCompleted -= HandleDialogueSequenceCompleted;
            DialogueManager.Instance.OnSequenceCompleting -= HandleDialogueSequenceCompleting;
        }
        _subscribedToDialogue = false;
    }

    private void HandleDialogueSequenceCompleting(DialogueSequenceSO completed)
    {
        if (completed == null || questMenuIntroDialogue == null) return;
        if (completed != taskmasterSkillTreeDialogue) return;
        // Chain while the Taskmaster box is still up, same as a highlight that starts on complete.
        PlayDialogueOnce(questMenuIntroDialogue, QuestsMenuIntroFlag);
    }

    private void HandleDialogueSequenceCompleted(DialogueSequenceSO completed)
    {
        HelpPatronProgress.HandleDialogueSequenceCompleted(completed);

        if (_pendingMaxFuelPurchaseDialogue)
        {
            _pendingMaxFuelPurchaseDialogue = false;
            TryPlayFirstUpgradePurchasedDialogue(firstUpgradeSkill, 1);
        }

        if (_pendingPurchaseDialogue != null)
        {
            if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
                return;

            DialogueSequenceSO pending = _pendingPurchaseDialogue;
            string flag = _pendingPurchaseFlag;
            _pendingPurchaseDialogue = null;
            _pendingPurchaseFlag = null;
            PlayDialogueOnce(pending, flag);
        }

        if (completed != null &&
            string.Equals(completed.setStoryFlagOnComplete, InventoryGuideDoneFlag, StringComparison.OrdinalIgnoreCase))
            MarkMenuGuidesSeen();
    }

    /// <summary>Menu tutorials already finished (or a later trial skipped them). Do not replay the spotlights.</summary>
    public static void ApplyMenuGuideSkipFromPrefs()
    {
        if (PlayerPrefs.GetInt(PrefsMenuGuidesShown, 0) != 1) return;
        SetStoryFlag(QuestsMenuIntroFlag);
        SetStoryFlag("quests_menu_opened");
        SetStoryFlag("quests_board_shown");
        SetStoryFlag("inventory_menu_opened");
        SetStoryFlag("inventory_guide_item_shown");
        SetStoryFlag(InventoryGuideDoneFlag);
    }

    public static void MarkMenuGuidesSeen()
    {
        PlayerPrefs.SetInt(PrefsMenuGuidesShown, 1);
        PlayerPrefs.Save();
        ApplyMenuGuideSkipFromPrefs();
    }

    /// <summary>Set a story flag (e.g. "intro_done", "met_mechanic"). Persists for session only unless you save it.</summary>
    public static void SetStoryFlag(string flag)
    {
        if (string.IsNullOrEmpty(flag)) return;
        StoryFlags.Add(flag.Trim());
    }

    /// <summary>Clear a single story flag.</summary>
    public static void ClearStoryFlag(string flag)
    {
        if (string.IsNullOrEmpty(flag)) return;
        StoryFlags.Remove(flag.Trim());
    }

    /// <summary>
    /// Wipe session story flags + run count. Called with the TEMP skill-tree wipe so Play Mode
    /// restarts do not keep tutorial / patron flags when Domain Reload is disabled.
    /// </summary>
    public static void ResetSessionState()
    {
        StoryFlags.Clear();
        _totalRunsCompleted = 0;
        PlayerPrefs.DeleteKey(PrefsPendingTrial1Key);
        ClearMenuGuidePrefs();
    }

    /// <summary>
    /// Delete the current profile. Used when the Overseer kicks the player out.
    /// The next menu load creates a fresh save.
    /// </summary>
    public static void WipeProfileAfterExpulsion()
    {
        SaveSystem.Delete();
        RacingSkillTreeManager.Instance?.ClearAllData();
        HelpPatronProgress.ClearAllData();
        ResetSessionState();
        if (DayTrialManager.Instance != null)
            DayTrialManager.Instance.ResetProgressionToStart();
        PlayerPrefs.DeleteKey("GM_PlayDepositOnLoad_v1");
        PlayerPrefs.DeleteKey("RacingTrial_Day");
        PlayerPrefs.DeleteKey("RacingTrial_Index");
        PlayerPrefs.DeleteKey("RacingTrial_AllDone");
        PlayerPrefs.DeleteKey("RacingTrial_Baseline");
        PlayerPrefs.Save();
    }

    /// <summary>Same Play Mode wipe as the skill-tree and quest keys. Not cleared between runs inside one session.</summary>
    public static void ClearMenuGuidePrefs()
    {
        PlayerPrefs.DeleteKey(PrefsMenuGuidesShown);
    }

    /// <summary>Returns true if the flag has been set.</summary>
    public static bool HasStoryFlag(string flag)
    {
        if (string.IsNullOrEmpty(flag)) return false;
        return StoryFlags.Contains(flag.Trim());
    }

    /// <summary>
    /// Treat opening-tutorial dialogue as already seen when starting past trial 1
    /// (debug jump to Track 2, or a loaded save that already cleared those gates).
    /// Call from Awake so <see cref="CheckTriggers"/> cannot play Init first.
    /// </summary>
    public static void ApplyOpeningNarrativeSkipFromProgress()
    {
        int trialIndex = 0;
        bool markPriorTrialsCompleted = false;

        var gm = GameManager_Racing.Instance;
        if (gm != null && gm.IsDebugForceStartTrial && gm.DebugStartTrialIndex > 0)
        {
            trialIndex = gm.DebugStartTrialIndex;
        }
        else if (DayTrialManager.Instance != null)
        {
            trialIndex = DayTrialManager.Instance.CurrentTrialIndex;
            markPriorTrialsCompleted = DayTrialManager.Instance.PersistAcrossSessions && trialIndex > 0;
        }

        if (trialIndex <= 0) return;
        MarkEarlyNarrativePassedForTrial(trialIndex, markPriorTrialsCompleted);
    }

    /// <summary>
    /// Skip Init / skill-tree intro / max-fuel tutorial / first-run controls when the player
    /// is already on a later trial. Does not invent "you beat trial 1" dialogue unless
    /// <paramref name="markPriorTrialsCompleted"/> is true (real save).
    /// </summary>
    public static void MarkEarlyNarrativePassedForTrial(int trialIndex, bool markPriorTrialsCompleted)
    {
        if (trialIndex <= 0) return;

        SetStoryFlag("init_finish");
        SetStoryFlag("init_shown");
        SetStoryFlag("skilltree_first_entry");
        SetStoryFlag("skilltree_first_shown");
        SetStoryFlag("tutorial_maxfuel_purchased");
        SetStoryFlag("can_afford_maxfuel_shown");
        SetStoryFlag("tutorial_maxfuel_clicked");
        SetStoryFlag("tutorial_maxfuel_cost_shown");
        SetStoryFlag(FirstRunControlsOverlay.ShownStoryFlag);

        if (!markPriorTrialsCompleted) return;

        for (int i = 0; i < trialIndex; i++)
        {
            int trialNumber = i + 1;
            SetStoryFlag($"trial{trialNumber}_complete");
            // Same as Taskmaster: a pending garage line must still play on the return
            // from beating the trial. Don't stamp _shown until CheckTriggers plays it.
            if (trialNumber == 1 && PlayerPrefs.GetInt(PrefsPendingTrial1Key, 0) == 1)
                continue;
            SetStoryFlag($"trial{trialNumber}_complete_shown");
        }
    }

    /// <summary>
    /// Same pattern as collecting The Taskmaster: set the garage trigger flag and
    /// remember it across the results→skill-tree scene reload.
    /// </summary>
    public static void MarkTrial1Complete()
    {
        SetStoryFlag(Trial1CompleteFlag);
        PlayerPrefs.SetInt(PrefsPendingTrial1Key, 1);
        PlayerPrefs.Save();
    }

    /// <summary>
    /// Call when the player completes a run (e.g. from GameManager_Racing).
    /// Increments run count only — post-run skill-tree dialogue is evaluated on
    /// <see cref="NotifyReturnedToSkillTree"/> so it does not play over the results screen.
    /// </summary>
    public static void NotifyRunCompleted()
    {
        _totalRunsCompleted++;
    }

    /// <summary>
    /// Call when the flow returns to the skill tree (after results, or boot).
    /// Evaluates garage overlay triggers (e.g. can-afford Max Fuel, run-count).
    /// </summary>
    public static void NotifyReturnedToSkillTree()
    {
        Instance?.CheckTriggers();
    }

    /// <summary>
    /// Call after a successful skill purchase. Plays the Max Fuel purchase dialogue once
    /// when the configured first-upgrade skill reaches level 1.
    /// </summary>
    public static void NotifySkillPurchased(SkillType type, int newLevel)
    {
        if (Instance == null) return;
        Instance.TryPlayFirstUpgradePurchasedDialogue(type, newLevel);
        Instance.TryPlayUnlockPurchaseDialogue(type, newLevel);
    }

    /// <summary>A run is loading. Hold the in-run tutorials until the day card is gone.</summary>
    public static void NotifyRunLoading()
    {
        if (Instance != null)
            Instance._dayCardFinishedThisRun = false;
    }

    /// <summary>Call when the DAY card has faded and the run is about to accept input.</summary>
    public static void NotifyDayCardFinished()
    {
        if (Instance == null) return;
        Instance._dayCardFinishedThisRun = true;
    }

    /// <summary>True when this run should hand off from the run card into the drift tutorial.</summary>
    public static bool IsDriftRunTutorialDue()
    {
        if (Instance == null || Instance.driftRunDialogue == null)
            return false;
        if (HasStoryFlag(DriftRunTutorialFlag))
            return false;
        return IsDriftUnlocked();
    }

    /// <summary>
    /// Start the one-time drift tutorial so its box fades in on its own.
    /// Call as the run card begins to leave, not while the load iris is still sealed.
    /// </summary>
    public static void PlayDriftRunTutorialFromRunCard()
    {
        Instance?.TryPlayDriftRunTutorial();
    }

    /// <summary>Get the number of runs completed this session (for conditions).</summary>
    public static int GetTotalRunsCompleted()
    {
        return _totalRunsCompleted;
    }

    /// <summary>Manually trigger dialogue by passing a sequence asset.</summary>
    public void PlayDialogue(DialogueSequenceSO sequence)
    {
        if (sequence == null) return;
        if (DialogueManager.Instance != null)
            DialogueManager.Instance.PlaySequence(sequence);
        else if (logTriggerChecks)
            Debug.LogWarning("[NarrativeDirector] No DialogueManager in scene; cannot play: " + sequence.name);
    }

    /// <summary>
    /// Play dialogue and reserve <paramref name="flagWhenDone"/> immediately so this trigger cannot fire again
    /// during the same session (fixes race: other <see cref="DialogueManager.OnSequenceCompleted"/> listeners
    /// may run before a "set flag on complete" callback and re-enter <see cref="CheckTriggers"/>).
    /// </summary>
    public void PlayDialogueOnce(DialogueSequenceSO sequence, string flagWhenDone)
    {
        if (sequence == null) return;
        if (HasStoryFlag(flagWhenDone)) return;
        if (DialogueManager.Instance == null) return;

        SetStoryFlag(flagWhenDone);
        if (string.Equals(flagWhenDone, Trial1CompleteShownFlag, StringComparison.OrdinalIgnoreCase))
        {
            PlayerPrefs.DeleteKey(PrefsPendingTrial1Key);
            PlayerPrefs.Save();
        }
        DialogueManager.Instance.PlaySequence(sequence);
    }

    private void TryPlayFirstUpgradePurchasedDialogue(SkillType type, int newLevel)
    {
        if (maxFuelPurchasedDialogue == null) return;
        if (type != firstUpgradeSkill || newLevel != 1) return;
        if (string.IsNullOrEmpty(maxFuelPurchasedFlag)) return;
        if (HasStoryFlag(maxFuelPurchasedFlag)) return;

        if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
        {
            _pendingMaxFuelPurchaseDialogue = true;
            if (logTriggerChecks)
                Debug.Log("[NarrativeDirector] Deferring Max Fuel purchase dialogue — another sequence is playing.");
            return;
        }

        if (logTriggerChecks)
            Debug.Log("[NarrativeDirector] First upgrade purchased — " + maxFuelPurchasedDialogue.name);

        PlayDialogueOnce(maxFuelPurchasedDialogue, maxFuelPurchasedFlag);
    }

    private void TryPlayUnlockPurchaseDialogue(SkillType type, int newLevel)
    {
        if (newLevel != 1) return;

        if (type == SkillType.ForcefieldUnlock)
            QueuePurchaseDialogue(forcefieldPurchasedDialogue, ForcefieldBoughtFlag);
        else if (type == SkillType.GrappleHookUnlock)
            QueuePurchaseDialogue(grapplePurchasedDialogue, GrappleBoughtFlag);
        else if (type == SkillType.CoinFriendUnlock)
            QueuePurchaseDialogue(coinCompadreDialogue, CoinCompadreExplainedFlag);
    }

    private void QueuePurchaseDialogue(DialogueSequenceSO sequence, string flag)
    {
        if (sequence == null || string.IsNullOrEmpty(flag)) return;
        if (HasStoryFlag(flag)) return;
        if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
        {
            _pendingPurchaseDialogue = sequence;
            _pendingPurchaseFlag = flag;
            return;
        }

        PlayDialogueOnce(sequence, flag);
    }

    private void TryPlayDriftRunTutorial()
    {
        if (driftRunDialogue == null || HasStoryFlag(DriftRunTutorialFlag))
            return;
        if (!IsDriftUnlocked())
            return;
        if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
            return;
        PlayDialogueOnce(driftRunDialogue, DriftRunTutorialFlag);
    }

    private void TickRunAbilityTutorials()
    {
        if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
            return;

        var gm = GameManager_Racing.Instance;
        if (!_dayCardFinishedThisRun)
            return;
        if (gm == null || !gm.IsGameplayLive || gm.ProgressState != GameManager_Racing.GameProgressState.InRun)
            return;

        CarController car = gm.ActiveCar;
        if (car == null || car.IsOutOfFuel || car.IsInCrash)
            return;

        if (TryPlayGrappleRunTutorial(car))
            return;
        TryPlayForcefieldRunTutorial(car);
    }

    private bool TryPlayGrappleRunTutorial(CarController car)
    {
        if (grappleRunDialogue == null || HasStoryFlag(GrappleRunTutorialFlag))
            return false;

        var quests = RacingQuestUnlockManager.Instance;
        if (quests == null || !quests.IsItemEquipped(RacingQuestRunItem.GrappleHook))
            return false;

        GrappleHook hook = car.GetComponent<GrappleHook>();
        if (hook == null || !hook.TryGetRangeTarget(out _))
            return false;

        PlayDialogueOnce(grappleRunDialogue, GrappleRunTutorialFlag);
        return true;
    }

    private void TryPlayForcefieldRunTutorial(CarController car)
    {
        if (forcefieldRunDialogue == null || HasStoryFlag(ForcefieldRunTutorialFlag))
            return;

        var quests = RacingQuestUnlockManager.Instance;
        if (quests == null || !quests.IsItemEquipped(RacingQuestRunItem.Forcefield))
            return;

        if (!IsTeachObstacleClose(car, forcefieldTeachRange))
            return;

        PlayDialogueOnce(forcefieldRunDialogue, ForcefieldRunTutorialFlag);
    }

    private static bool IsDriftUnlocked()
    {
        var skills = RacingSkillTreeManager.Instance;
        return skills != null && skills.GetLevel(SkillType.DriftUnlock) > 0;
    }

    private static bool IsTeachObstacleClose(CarController car, float range)
    {
        if (car == null || range <= 0f)
            return false;

        Vector3 origin = car.transform.position;
        int mask = LayerMask.GetMask("Wall", "Creatures", "Environment", "NPCCar", "Log", "Projectile");
        int count = Physics.OverlapSphereNonAlloc(origin, range, TeachOverlap, mask, QueryTriggerInteraction.Ignore);
        Vector3 forward = car.transform.forward;
        forward.y = 0f;
        if (forward.sqrMagnitude < 1e-6f)
            forward = Vector3.forward;
        else
            forward.Normalize();

        for (int i = 0; i < count; i++)
        {
            Collider col = TeachOverlap[i];
            TeachOverlap[i] = null;
            if (col == null || col.isTrigger)
                continue;
            if (col.transform.IsChildOf(car.transform))
                continue;

            bool threat = false;
            RacingObstacle obstacle = col.GetComponentInParent<RacingObstacle>();
            if (obstacle != null && !obstacle.SoftCrashConsumed)
                threat = true;

            TrackCreature creature = col.GetComponentInParent<TrackCreature>();
            if (creature != null && creature.IsLargeCreature && !creature.IsDead)
                threat = true;

            if (!threat)
                continue;

            Vector3 to = col.bounds.center - origin;
            to.y = 0f;
            if (to.sqrMagnitude < 1f)
                continue;
            if (Vector3.Dot(forward, to.normalized) < 0.2f)
                continue;
            return true;
        }

        return false;
    }

    /// <summary>Evaluate trigger entries and play the first matching sequence (once per condition).</summary>
    public void CheckTriggers()
    {
        HelpPatronProgress.PrepareForTriggerCheck();
        if (PlayerPrefs.GetInt(PrefsPendingTrial1Key, 0) == 1)
            SetStoryFlag(Trial1CompleteFlag);

        if (DialogueManager.Instance != null && DialogueManager.Instance.IsPlaying)
            return;

        for (int i = 0; i < triggerEntries.Length; i++)
        {
            var entry = triggerEntries[i];
            if (entry.sequence == null) continue;
            if (!entry.condition.Evaluate())
                continue;
            if (entry.playOnce && HasStoryFlag(entry.flagWhenPlayed))
                continue;

            if (logTriggerChecks)
                Debug.Log("[NarrativeDirector] Trigger: " + entry.sequence.name);

            if (entry.playOnce && !string.IsNullOrEmpty(entry.flagWhenPlayed))
                PlayDialogueOnce(entry.sequence, entry.flagWhenPlayed);
            else
                PlayDialogue(entry.sequence);

            break; // one trigger per check
        }
    }
}

/// <summary>
/// Defines when to play a dialogue sequence (condition + play-once flag).
/// </summary>
[Serializable]
public class NarrativeTriggerEntry
{
    [Tooltip("Dialogue sequence to play when condition is met.")]
    public DialogueSequenceSO sequence;

    [Tooltip("When to play this sequence.")]
    public NarrativeTriggerCondition condition = new NarrativeTriggerCondition();

    [Tooltip("If true, only play once per session (or use flagWhenPlayed for persistence).")]
    public bool playOnce = true;

    [Tooltip("Story flag set as soon as this sequence starts (dedupe / block re-trigger before OnSequenceCompleted order issues).")]
    public string flagWhenPlayed = "";
}

/// <summary>
/// Condition for when to trigger narrative dialogue.
/// </summary>
[Serializable]
public class NarrativeTriggerCondition
{
    public enum TriggerType
    {
        Always,
        FirstRunOnly,              // total runs completed == 0
        CanAffordFirstMaxFuel,     // can buy Max Fuel level 1 (still at level 0)
        RunCountEquals,            // total runs == value
        RunCountAtLeast,           // total runs >= value
        HasStoryFlag,              // a flag is set
        DoesNotHaveStoryFlag,
        ForcefieldQuestReady,      // quest done, unlock node not bought yet
        GrappleQuestReady,
        ForcefieldEquipReady,      // node bought, item not equipped yet
        GrappleEquipReady,
        CoinCompadreExplainReady   // compadre owned, explanation not shown yet
    }

    public TriggerType type = TriggerType.FirstRunOnly;
    [Tooltip("Used for RunCountEquals, RunCountAtLeast.")]
    public int runCountValue = 1;
    [Tooltip("Used for HasStoryFlag, DoesNotHaveStoryFlag.")]
    public string storyFlag = "";

    public bool Evaluate()
    {
        int runs = NarrativeDirector.GetTotalRunsCompleted();
        switch (type)
        {
            case TriggerType.Always:
                return true;
            case TriggerType.FirstRunOnly:
                return runs == 0;
            case TriggerType.CanAffordFirstMaxFuel:
                return CanAffordFirstMaxFuelUpgrade();
            case TriggerType.RunCountEquals:
                return runs == runCountValue;
            case TriggerType.RunCountAtLeast:
                return runs >= runCountValue;
            case TriggerType.HasStoryFlag:
                return !string.IsNullOrEmpty(storyFlag) && NarrativeDirector.HasStoryFlag(storyFlag);
            case TriggerType.DoesNotHaveStoryFlag:
                return string.IsNullOrEmpty(storyFlag) || !NarrativeDirector.HasStoryFlag(storyFlag);
            case TriggerType.ForcefieldQuestReady:
                return IsQuestNodeUnpurchased(RacingQuestType.Forcefield, SkillType.ForcefieldUnlock);
            case TriggerType.GrappleQuestReady:
                return IsQuestNodeUnpurchased(RacingQuestType.GrappleHook, SkillType.GrappleHookUnlock);
            case TriggerType.ForcefieldEquipReady:
                return IsQuestItemWaitingToEquip(RacingQuestType.Forcefield, SkillType.ForcefieldUnlock, RacingQuestRunItem.Forcefield);
            case TriggerType.GrappleEquipReady:
                return IsQuestItemWaitingToEquip(RacingQuestType.GrappleHook, SkillType.GrappleHookUnlock, RacingQuestRunItem.GrappleHook);
            case TriggerType.CoinCompadreExplainReady:
                return IsCoinCompadreOwnedOnSkillTree();
            default:
                return false;
        }
    }

    private static bool IsOnSkillTreeForTutorial()
    {
        var gm = GameManager_Racing.Instance;
        if (gm == null) return false;
        var state = gm.ProgressState;
        return state == GameManager_Racing.GameProgressState.SkillTree
            || state == GameManager_Racing.GameProgressState.MainMenu;
    }

    private static bool IsQuestUnlocked(RacingQuestType quest)
    {
        var mgr = RacingQuestUnlockManager.Instance;
        if (mgr == null) return false;
        switch (quest)
        {
            case RacingQuestType.Forcefield: return mgr.IsForcefieldUnlocked;
            case RacingQuestType.GrappleHook: return mgr.IsGrappleHookUnlocked;
            default: return false;
        }
    }

    private static bool IsCoinCompadreOwnedOnSkillTree()
    {
        if (!IsOnSkillTreeForTutorial())
            return false;
        var skills = RacingSkillTreeManager.Instance;
        return skills != null && skills.GetLevel(SkillType.CoinFriendUnlock) > 0;
    }

    private static bool IsQuestNodeUnpurchased(RacingQuestType quest, SkillType skill)
    {
        if (!IsOnSkillTreeForTutorial() || !IsQuestUnlocked(quest))
            return false;
        var skills = RacingSkillTreeManager.Instance;
        return skills != null && skills.GetLevel(skill) == 0;
    }

    private static bool IsQuestItemWaitingToEquip(RacingQuestType quest, SkillType skill, RacingQuestRunItem item)
    {
        if (!IsOnSkillTreeForTutorial() || !IsQuestUnlocked(quest))
            return false;
        var skills = RacingSkillTreeManager.Instance;
        var items = RacingQuestUnlockManager.Instance;
        if (skills == null || items == null) return false;
        if (skills.GetLevel(skill) <= 0) return false;
        return !items.IsItemEquipped(item);
    }

    /// <summary>
    /// True when Max Fuel is still unpurchased and the player can afford its first level.
    /// </summary>
    private static bool CanAffordFirstMaxFuelUpgrade()
    {
        var mgr = RacingSkillTreeManager.Instance;
        if (mgr == null) return false;
        if (mgr.GetLevel(SkillType.MaxFuel_Add) != 0) return false;
        return mgr.CanAffordNextLevel(SkillType.MaxFuel_Add);
    }
}
