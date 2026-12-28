using Modules.Records.Domain.Entities;

namespace Modules.Records.Application.Hotkeys;

/// <summary>
/// What a keyboard shortcut a user chooses for themselves has to be (roadmap 5.3): a modifier or two and one key, as the
/// browser names them (<c>Alt+N</c>, <c>Ctrl+Shift+S</c>, <c>F2</c>, <c>Escape</c>), and not one the browser keeps for
/// itself or the app already uses. Typing keys (a letter or a digit) need Alt or Ctrl, so a shortcut never swallows text.
/// The Meta key is not supported: the pages and the React app both ignore a shortcut pressed with it.
/// </summary>
public static class HotkeyRules
{
    /// <summary>The key the command palette takes (Ctrl+K, and Cmd+K on a Mac), so no action can be bound to it.</summary>
    public const string CommandPalette = "Ctrl+K";

    // Key combinations a browser acts on before the page sees them, or that the page cannot take back without breaking
    // something the user expects (copy, find, print, the address bar, reload, tabs and windows). Compared normalised.
    private static readonly HashSet<string> Reserved = new(StringComparer.Ordinal)
    {
        // Tabs and windows: the page never sees these, or a script cannot cancel them.
        "Ctrl+N", "Ctrl+T", "Ctrl+W", "Ctrl+Q", "Ctrl+Shift+N", "Ctrl+Shift+T", "Ctrl+Shift+W", "Ctrl+Shift+Q", "Alt+F4",
        // Address bar, search, history, downloads, reload, print, save, view source and the other things a browser owns.
        "Ctrl+L", "Alt+D", "Ctrl+F", "Ctrl+G", "Ctrl+H", "Ctrl+J", "Ctrl+D", "Ctrl+P", "Ctrl+S", "Ctrl+O", "Ctrl+U", "Ctrl+R",
        "Ctrl+Shift+R", "Ctrl+Shift+I", "Ctrl+Shift+J", "Ctrl+Shift+Delete", "Alt+F", "Alt+E",
        // Editing: a text box would lose it.
        "Ctrl+A", "Ctrl+C", "Ctrl+V", "Ctrl+X", "Ctrl+Z", "Ctrl+Y",
    };

    // Function keys the browser keeps: help, find next, reload, the address bar, caret browsing, the menu, full screen, the developer tools.
    private static readonly HashSet<string> ReservedFunctionKeys = new(StringComparer.Ordinal)
    {
        "F1", "F3", "F5", "F6", "F7", "F10", "F11", "F12",
    };

    /// <summary>
    /// The shortcut as it is stored and shown (modifiers in the order Ctrl, Alt, Shift; a letter in capitals), or null when
    /// <paramref name="binding"/> is not a shortcut this system can bind.
    /// </summary>
    public static string? Normalize(string? binding)
    {
        if (string.IsNullOrWhiteSpace(binding))
            return null;
        var parts = binding.Split('+', StringSplitOptions.TrimEntries);
        if (parts.Length == 0 || parts.Any(p => p.Length == 0))
            return null;

        var key = parts[^1];
        var ctrl = false;
        var alt = false;
        var shift = false;
        foreach (var modifier in parts[..^1])
        {
            switch (modifier.ToLowerInvariant())
            {
                case "ctrl" when !ctrl: ctrl = true; break;
                case "alt" when !alt: alt = true; break;
                case "shift" when !shift: shift = true; break;
                default: return null; // an unknown modifier, Meta, or the same modifier twice
            }
        }

        string name;
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0]))
            name = key.ToUpperInvariant();
        else if (key.Length is 2 or 3 && (key[0] is 'F' or 'f') && int.TryParse(key.AsSpan(1), out var n) && n is >= 1 and <= 12
                 && key[1] != '0' && key[1..].All(char.IsAsciiDigit))
            name = "F" + n;
        else if (string.Equals(key, "Escape", StringComparison.OrdinalIgnoreCase) || string.Equals(key, "Esc", StringComparison.OrdinalIgnoreCase))
            name = "Escape";
        else
            return null;

        var isTypingKey = name.Length == 1;
        if (isTypingKey && !ctrl && !alt)
            return null; // a bare letter or Shift+letter would be typed into a field

        if (shift && char.IsAsciiDigit(name[0]) && name.Length == 1)
            return null; // with Shift held the browser reports the symbol (! for 1), so the shortcut could never match

        return string.Concat(ctrl ? "Ctrl+" : "", alt ? "Alt+" : "", shift ? "Shift+" : "", name);
    }

    /// <summary>Why <paramref name="binding"/> cannot be a shortcut, or null when it can (before conflicts with the other actions).</summary>
    public static string? Problem(string binding)
    {
        var normalized = Normalize(binding);
        if (normalized is null)
            return $"\"{binding.Trim()}\" is not a shortcut. Use keys like Alt+N, Ctrl+Shift+S, F2 or Escape; a letter or digit needs Alt or Ctrl.";
        if (IsBrowserReserved(normalized))
            return $"{normalized} is reserved by the browser. Choose another shortcut.";
        if (string.Equals(normalized, CommandPalette, StringComparison.Ordinal))
            return $"{normalized} opens the command palette. Choose another shortcut.";
        return null;
    }

    public static bool IsBrowserReserved(string normalized) =>
        Reserved.Contains(normalized) || ReservedFunctionKeys.Contains(normalized) || IsTabSwitch(normalized);

    // Ctrl+1 to Ctrl+9 and Ctrl+0 switch and zoom tabs; Alt+Left and Alt+Right (history) are not bindable anyway.
    private static bool IsTabSwitch(string normalized) =>
        normalized.StartsWith("Ctrl+", StringComparison.Ordinal) && normalized.Length == 6 && char.IsAsciiDigit(normalized[^1]);

    /// <summary>Two shortcuts are the same keys when they normalise alike; ones that cannot be read compare as typed.</summary>
    public static bool Same(string a, string b) =>
        string.Equals(Normalize(a) ?? a, Normalize(b) ?? b, StringComparison.OrdinalIgnoreCase);

    /// <summary>The label an action goes by in a message.</summary>
    public static string Label(string action) => action switch
    {
        HotkeyActions.New => "New",
        HotkeyActions.Modify => "Modify",
        HotkeyActions.Save => "Save",
        HotkeyActions.Release => "Release",
        _ => action,
    };
}
