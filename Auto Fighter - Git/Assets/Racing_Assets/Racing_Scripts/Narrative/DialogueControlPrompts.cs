using System.Collections.Generic;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Turns a dialogue flag like {btn:Drift} into the button the player is actually using.
/// Reads the live binding, so a later rebind changes the word without a new line.
/// </summary>
public static class DialogueControlPrompts
{
    static readonly List<string> Seen = new List<string>(4);
    static UIManager_Racing _symbols;

    public static string ForAction(string actionName)
    {
        if (string.IsNullOrWhiteSpace(actionName))
            return "";

        actionName = actionName.Trim();
        var reader = RacingInputReader.Instance;
        var device = reader != null
            ? reader.PromptDevice
            : RacingInputReader.ControlPromptDevice.KeyboardMouse;

        if (IsAdvanceAlias(actionName))
            return AdvanceLabel(device);

        if (reader == null)
            return actionName;

        InputAction action = reader.FindNamedAction(actionName);
        if (action == null)
            return actionName;

        string label = BindingsLabel(action, device);
        if (string.IsNullOrEmpty(label))
        {
            var other = device == RacingInputReader.ControlPromptDevice.Gamepad
                ? RacingInputReader.ControlPromptDevice.KeyboardMouse
                : RacingInputReader.ControlPromptDevice.Gamepad;
            label = BindingsLabel(action, other);
        }

        return string.IsNullOrEmpty(label) ? actionName : label;
    }

    static bool IsAdvanceAlias(string actionName)
    {
        return string.Equals(actionName, "Advance", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(actionName, "Continue", System.StringComparison.OrdinalIgnoreCase)
            || string.Equals(actionName, "Confirm", System.StringComparison.OrdinalIgnoreCase);
    }

    static string AdvanceLabel(RacingInputReader.ControlPromptDevice device)
    {
        if (device == RacingInputReader.ControlPromptDevice.Gamepad)
            return PrettyPad("buttonSouth");

        var dialogue = DialogueManager.Instance;
        KeyCode key = dialogue != null ? dialogue.AdvanceKey : KeyCode.Space;
        return PrettyKeyCode(key);
    }

    static string BindingsLabel(InputAction action, RacingInputReader.ControlPromptDevice device)
    {
        Seen.Clear();
        var bindings = action.bindings;
        for (int i = 0; i < bindings.Count; i++)
        {
            InputBinding binding = bindings[i];
            if (binding.isComposite)
                continue;

            string path = string.IsNullOrEmpty(binding.effectivePath) ? binding.path : binding.effectivePath;
            if (!MatchesDevice(path, device))
                continue;

            string pretty = PrettyPath(path);
            if (string.IsNullOrEmpty(pretty))
                continue;

            bool duplicate = false;
            for (int s = 0; s < Seen.Count; s++)
            {
                if (string.Equals(Seen[s], pretty, System.StringComparison.OrdinalIgnoreCase))
                {
                    duplicate = true;
                    break;
                }
            }
            if (!duplicate)
                Seen.Add(pretty);
        }

        return Seen.Count == 0 ? "" : string.Join(" / ", Seen);
    }

    static bool MatchesDevice(string path, RacingInputReader.ControlPromptDevice device)
    {
        if (string.IsNullOrEmpty(path))
            return false;

        bool pad = path.StartsWith("<Gamepad>/", System.StringComparison.Ordinal);
        if (device == RacingInputReader.ControlPromptDevice.Gamepad)
            return pad;

        return path.StartsWith("<Keyboard>/", System.StringComparison.Ordinal)
            || path.StartsWith("<Mouse>/", System.StringComparison.Ordinal);
    }

    static string PrettyPath(string path)
    {
        if (path.StartsWith("<Gamepad>/", System.StringComparison.Ordinal))
            return PrettyPad(path.Substring("<Gamepad>/".Length));

        if (path.StartsWith("<Mouse>/", System.StringComparison.Ordinal))
        {
            string control = path.Substring("<Mouse>/".Length);
            if (control.StartsWith("leftButton", System.StringComparison.Ordinal)) return "Left Click";
            if (control.StartsWith("rightButton", System.StringComparison.Ordinal)) return "Right Click";
            if (control.StartsWith("middleButton", System.StringComparison.Ordinal)) return "Middle Click";
        }

        string readable = InputControlPath.ToHumanReadableString(
            path, InputControlPath.HumanReadableStringOptions.OmitDevice);
        return string.IsNullOrEmpty(readable) ? path : readable;
    }

    static string PrettyPad(string control)
    {
        int slash = control.IndexOf('/');
        string root = slash >= 0 ? control.Substring(0, slash) : control;
        bool ps = UsePlayStation();
        switch (root)
        {
            case "buttonSouth": return ps ? "Cross" : "A";
            case "buttonEast": return ps ? "Circle" : "B";
            case "buttonWest": return ps ? "Square" : "X";
            case "buttonNorth": return ps ? "Triangle" : "Y";
            case "leftShoulder": return ps ? "L1" : "LB";
            case "rightShoulder": return ps ? "R1" : "RB";
            case "leftTrigger": return ps ? "L2" : "LT";
            case "rightTrigger": return ps ? "R2" : "RT";
            case "leftStickPress": return ps ? "L3" : "LS";
            case "rightStickPress": return ps ? "R3" : "RS";
            case "leftStick": return "Left Stick";
            case "rightStick": return "Right Stick";
            case "start": return ps ? "Options" : "Menu";
            case "select": return ps ? "Share" : "View";
            case "dpad": return "D-Pad";
            default: return root;
        }
    }

    static bool UsePlayStation()
    {
        Gamepad pad = Gamepad.current;
        if (pad != null && !string.IsNullOrEmpty(pad.layout))
        {
            string layout = pad.layout;
            if (layout.IndexOf("DualShock", System.StringComparison.OrdinalIgnoreCase) >= 0
                || layout.IndexOf("DualSense", System.StringComparison.OrdinalIgnoreCase) >= 0
                || layout.IndexOf("PlayStation", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return true;
            if (layout.IndexOf("XInput", System.StringComparison.OrdinalIgnoreCase) >= 0
                || layout.IndexOf("Xbox", System.StringComparison.OrdinalIgnoreCase) >= 0)
                return false;
        }

        if (_symbols == null)
            _symbols = Object.FindObjectOfType<UIManager_Racing>(true);
        return _symbols == null || _symbols.UsePlayStationSymbols;
    }

    static string PrettyKeyCode(KeyCode key)
    {
        if (key == KeyCode.None)
            return "Space";

        string raw = key.ToString();
        if (raw.StartsWith("Alpha", System.StringComparison.Ordinal) && raw.Length > 5)
            return raw.Substring(5);

        var built = new StringBuilder(raw.Length + 4);
        for (int i = 0; i < raw.Length; i++)
        {
            if (i > 0 && char.IsUpper(raw[i]) && !char.IsUpper(raw[i - 1]))
                built.Append(' ');
            built.Append(raw[i]);
        }
        return built.ToString();
    }
}
