using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Shows a normal line, or a player-choice line, without leaving both sets of fields in the way.
/// Turning on Prompt Player Choice opens three response slots.
/// </summary>
[CustomPropertyDrawer(typeof(DialogueLineData))]
public class DialogueLineDataDrawer : PropertyDrawer
{
    private const float Gap = 2f;

    public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
    {
        EditorGUI.BeginProperty(position, label, property);

        // The incoming rect is already indented. PropertyField would indent again.
        int previousIndent = EditorGUI.indentLevel;
        EditorGUI.indentLevel = 0;

        Rect row = new Rect(position.x, position.y, position.width, EditorGUIUtility.singleLineHeight);
        property.isExpanded = EditorGUI.Foldout(row, property.isExpanded, BuildLabel(property, label), true);
        if (property.isExpanded)
        {
            float y = row.yMax + Gap;
            DrawFields(property, position.x + 15f, ref y, Mathf.Max(0f, position.width - 15f));
        }

        EditorGUI.indentLevel = previousIndent;
        EditorGUI.EndProperty();
    }

    public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
    {
        float height = EditorGUIUtility.singleLineHeight;
        if (!property.isExpanded)
            return height;

        height += Gap;
        bool prompt = property.FindPropertyRelative("promptPlayerChoice").boolValue;
        height += Height(property, "speakerTag");
        height += Height(property, "promptPlayerChoice");
        if (prompt)
            height += Height(property, "choices");
        else
        {
            height += Height(property, "speakerName");
            height += Height(property, "text");
            height += Height(property, "autoAdvance");
            if (property.FindPropertyRelative("autoAdvance").boolValue)
                height += Height(property, "autoAdvanceSeconds");
        }
        height += Height(property, "portrait");
        height += Height(property, "delayBeforeShow");
        return height;
    }

    private static void DrawFields(SerializedProperty property, float x, ref float y, float width)
    {
        Draw(property, "speakerTag", x, ref y, width);

        SerializedProperty prompt = property.FindPropertyRelative("promptPlayerChoice");
        EditorGUI.BeginChangeCheck();
        Draw(property, "promptPlayerChoice", x, ref y, width);
        if (EditorGUI.EndChangeCheck() && prompt.boolValue)
        {
            SerializedProperty choices = property.FindPropertyRelative("choices");
            if (choices != null && choices.arraySize < DialogueChoiceOption.MaxCount)
                choices.arraySize = DialogueChoiceOption.MaxCount;
        }

        if (prompt.boolValue)
            Draw(property, "choices", x, ref y, width);
        else
        {
            Draw(property, "speakerName", x, ref y, width);
            Draw(property, "text", x, ref y, width);
            Draw(property, "autoAdvance", x, ref y, width);
            if (property.FindPropertyRelative("autoAdvance").boolValue)
                Draw(property, "autoAdvanceSeconds", x, ref y, width);
        }

        Draw(property, "portrait", x, ref y, width);
        Draw(property, "delayBeforeShow", x, ref y, width);
    }

    private static void Draw(SerializedProperty parent, string name, float x, ref float y, float width)
    {
        SerializedProperty property = parent.FindPropertyRelative(name);
        if (property == null) return;
        float h = EditorGUI.GetPropertyHeight(property, true);
        EditorGUI.PropertyField(new Rect(x, y, width, h), property, true);
        y += h + Gap;
    }

    private static float Height(SerializedProperty parent, string name)
    {
        SerializedProperty property = parent.FindPropertyRelative(name);
        if (property == null) return 0f;
        return EditorGUI.GetPropertyHeight(property, true) + Gap;
    }

    private static GUIContent BuildLabel(SerializedProperty property, GUIContent fallback)
    {
        string title = fallback.text;
        SerializedProperty prompt = property.FindPropertyRelative("promptPlayerChoice");
        if (prompt != null && prompt.boolValue)
            return new GUIContent(title + "  —  Player choice", fallback.tooltip);

        SerializedProperty speaker = property.FindPropertyRelative("speakerName");
        string name = speaker != null ? StripRichText(speaker.stringValue) : "";
        if (string.IsNullOrEmpty(name))
            return fallback;
        if (name.Length > 32)
            name = name.Substring(0, 32) + "...";
        return new GUIContent(title + "  —  " + name, fallback.tooltip);
    }

    private static string StripRichText(string value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        return Regex.Replace(value, "<.*?>", "").Trim();
    }
}
