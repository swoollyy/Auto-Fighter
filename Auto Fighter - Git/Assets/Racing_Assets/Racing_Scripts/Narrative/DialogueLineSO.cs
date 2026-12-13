using UnityEngine;

/// <summary>
/// Speaker identity used to look up Dialogue Box FX blob colors on the parent sequence.
/// ??? (unrevealed) uses Overseer — same character, different display name.
/// </summary>
public enum DialogueSpeakerTag
{
    Overseer = 0,
    Player = 1,
    Mechanic = 2,
    Taskmaster = 3,
}

/// <summary>
/// Fill + rim colors for both layered Dialogue Box FX goo panels.
/// </summary>
[System.Serializable]
public class DialogueBlobColorSet
{
    [Header("Dialogue Box FX 1")]
    [Tooltip("Fill color (_Color) for Dialogue Box FX layer 1.")]
    public Color blob1FillColor = new Color(0.066f, 0.066f, 0.066f, 1f);

    [Tooltip("Rim / blob color (_RimColor) for Dialogue Box FX layer 1.")]
    public Color blob1RimColor = new Color(0.17f, 0.17f, 0.17f, 1f);

    [Header("Dialogue Box FX 2")]
    [Tooltip("Fill color (_Color) for Dialogue Box FX layer 2.")]
    public Color blob2FillColor = new Color(0.066f, 0.066f, 0.066f, 1f);

    [Tooltip("Rim / blob color (_RimColor) for Dialogue Box FX layer 2.")]
    public Color blob2RimColor = new Color(0.17f, 0.17f, 0.17f, 1f);

    public static DialogueBlobColorSet DefaultGray()
    {
        return new DialogueBlobColorSet();
    }

    public static DialogueBlobColorSet DefaultOverseer()
    {
        return new DialogueBlobColorSet
        {
            blob1FillColor = new Color(0.12f, 0.015f, 0.015f, 1f),
            blob1RimColor = new Color(0.6039216f, 0f, 0f, 1f),
            blob2FillColor = new Color(0.2f, 0.02f, 0.02f, 0.85f),
            blob2RimColor = new Color(0.9f, 0.08f, 0.08f, 1f),
        };
    }

    public static DialogueBlobColorSet DefaultPlayer()
    {
        return new DialogueBlobColorSet
        {
            blob1FillColor = new Color(0.1f, 0.16f, 0.04f, 1f),
            blob1RimColor = new Color(0.61960787f, 1f, 0.23137255f, 1f),
            blob2FillColor = new Color(0.14f, 0.22f, 0.05f, 0.85f),
            blob2RimColor = new Color(0.75f, 1f, 0.4f, 1f),
        };
    }

    public static DialogueBlobColorSet DefaultMechanic()
    {
        return new DialogueBlobColorSet
        {
            blob1FillColor = new Color(0.05f, 0.09f, 0.12f, 1f),
            blob1RimColor = new Color(0.30980393f, 0.53333336f, 0.6431373f, 1f),
            blob2FillColor = new Color(0.08f, 0.14f, 0.18f, 0.85f),
            blob2RimColor = new Color(0.45f, 0.75f, 0.95f, 1f),
        };
    }

    public static DialogueBlobColorSet DefaultTaskmaster()
    {
        return new DialogueBlobColorSet
        {
            blob1FillColor = new Color(0.18f, 0.11f, 0.01f, 1f),
            blob1RimColor = new Color(0.925f, 0.706f, 0f, 1f),
            blob2FillColor = new Color(0.25f, 0.16f, 0.02f, 0.85f),
            blob2RimColor = new Color(1f, 0.84f, 0.25f, 1f),
        };
    }

    public static DialogueBlobColorSet DefaultNeutral()
    {
        return new DialogueBlobColorSet
        {
            blob1FillColor = new Color(0.10f, 0.10f, 0.11f, 1f),
            blob1RimColor = new Color(0.78f, 0.78f, 0.82f, 1f),
            blob2FillColor = new Color(0.16f, 0.16f, 0.18f, 0.85f),
            blob2RimColor = new Color(0.62f, 0.62f, 0.66f, 1f),
        };
    }
}

/// <summary>
/// How a player response reads. Hovering it recolors the dialogue box.
/// Positive uses this sequence's Player colors. Negative uses Overseer colors.
/// Neutral uses the sequence's Neutral colors.
/// </summary>
public enum DialogueChoiceTone
{
    Neutral = 0,
    Positive = 1,
    Negative = 2,
}

/// <summary>
/// One response the player can pick on a choice line.
/// Follow-up lines play only for this pick. They can be a short reaction or a whole different conversation, including more choices.
/// </summary>
[System.Serializable]
public class DialogueChoiceOption
{
    public const int MaxCount = 3;

    [TextArea(1, 3)]
    [Tooltip("What the player sees for this response. Leave empty to hide this slot. Rich text tags work.")]
    public string optionText = "";

    [Tooltip("Lines that play only if the player picks this. After they finish, the sequence continues with the next line after the choice — unless End Conversation After is on.")]
    public DialogueLineData[] followUpLines = new DialogueLineData[0];

    [Tooltip("Stop the whole sequence after this choice's follow-up lines, instead of returning to the lines that come after the choice.")]
    public bool endConversationAfter;

    [Tooltip("Optional story flag set the moment this option is picked (for later triggers).")]
    public string setStoryFlagOnPick = "";

    [Tooltip("Hover color. Positive uses this sequence's Player blob colors. Negative uses Overseer. Neutral uses Neutral Colors on the sequence.")]
    public DialogueChoiceTone tone = DialogueChoiceTone.Neutral;

    [Tooltip("Picking this kicks the player out. The screen shakes, cuts to black, this save is deleted, and the main menu opens under the goo iris.")]
    public bool expelPlayerOnPick;
}

/// <summary>
/// Single line of dialogue: speaker name, text, and optional display settings.
/// Used inside DialogueSequenceSO. A line can instead be a player choice prompt.
/// </summary>
[System.Serializable]
public class DialogueLineData
{
    [Tooltip("Who is speaking — drives Dialogue Box FX blob colors from this sequence's tag palettes. ??? uses Overseer. On a player choice, the name is hidden but this tag still colors the box (Player is the usual pick).")]
    public DialogueSpeakerTag speakerTag = DialogueSpeakerTag.Player;

    [Tooltip("Display name of the speaker (e.g. \"Mechanic\", \"Rival\"). Ignored on player-choice lines — the name is left blank.")]
    public string speakerName = "";

    [TextArea(2, 5)]
    [Tooltip("The dialogue text to show. Ignored on player-choice lines — the options replace it. {player_name} and {class} fill in live. {btn:Drift} (or {control:Drift}) fills with the button currently bound to that action for the device in use, and follows rebinds.")]
    public string text = "";

    [Tooltip("Optional: portrait sprite for this line. Leave empty to keep previous or use default.")]
    public Sprite portrait;

    [Tooltip("Optional: delay in seconds before this line is shown (after previous line is dismissed).")]
    public float delayBeforeShow;

    [Tooltip("If true, advance automatically after autoAdvanceSeconds (e.g. for cutscene narration). Ignored on player-choice lines.")]
    public bool autoAdvance;

    [Min(0.5f)]
    [Tooltip("Seconds before auto-advancing (only if autoAdvance is true).")]
    public float autoAdvanceSeconds = 2f;

    [Tooltip("Turn this line into a player choice. The speaker name is blank and up to 3 responses are shown in the dialogue box. Each response plays its own follow-up lines, then the sequence continues with the next line (shared dialogue) unless that response ends the conversation.")]
    public bool promptPlayerChoice;

    [Tooltip("Up to 3 responses. Empty option text is hidden. Put lines that differ by answer under that response. Put lines that always play next after this element in the main sequence.")]
    public DialogueChoiceOption[] choices = new DialogueChoiceOption[0];
}
