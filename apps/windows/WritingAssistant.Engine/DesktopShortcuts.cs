using System.Globalization;
using System.Text.Json.Serialization;
using TypeOn.Preferences;

namespace WritingAssistant.Engine;

public enum ShortcutAction { Review, ReviewDocument, PickSnippet, CreateSnippet, Rewrite, ChatWithSelection, ReviewAtCaret, NextIssue, PreviousIssue, UndoInlineDismiss }

[Flags]
public enum ShortcutModifiers : uint { Alt = 1, Ctrl = 2, Shift = 4 }

public readonly record struct ShortcutChord(ShortcutModifiers Modifiers, uint Key)
{
    [JsonIgnore]
    public string KeyName => Key is >= 0x70 and <= 0x7a ? $"F{Key - 0x6f}" : ((char)Key).ToString();

    public override string ToString() => $"{ModifierName(Modifiers)}+{KeyName}";

    public static string ModifierName(ShortcutModifiers modifiers) => string.Join("+", Enum.GetValues<ShortcutModifiers>()
        .OrderBy(modifier => modifier == ShortcutModifiers.Ctrl ? 0 : (uint)modifier)
        .Where(modifier => modifiers.HasFlag(modifier)));

    public static bool TryParse(ShortcutModifiers modifiers, string key, out ShortcutChord chord)
    {
        string name = key.Trim().ToUpperInvariant();
        uint code = name.Length == 1 ? name[0] : 0u;
        if (name.StartsWith('F') && uint.TryParse(name.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out uint number) &&
            number is >= 1 and <= 11)
            code = 0x6f + number;
        chord = new(modifiers, code);
        return chord.IsSupported();
    }

    internal bool IsSupported() => (Modifiers is (ShortcutModifiers.Ctrl | ShortcutModifiers.Shift)
        or (ShortcutModifiers.Alt | ShortcutModifiers.Shift) or (ShortcutModifiers.Ctrl | ShortcutModifiers.Alt)
        or (ShortcutModifiers.Ctrl | ShortcutModifiers.Alt | ShortcutModifiers.Shift))
        && Key is ((>= 'A' and <= 'Z') or (>= '0' and <= '9') or (>= 0x70 and <= 0x7a));
}

public sealed class ShortcutPreferences(string path, bool reviewForQa = false)
{
    private const ShortcutModifiers CtrlShift = ShortcutModifiers.Ctrl | ShortcutModifiers.Shift;
    public static ShortcutChord AlternateReview { get; } = new(CtrlShift | ShortcutModifiers.Alt, 'W');
    public IReadOnlyList<ShortcutAction> Actions { get; } = reviewForQa
        ? [ShortcutAction.Review, ShortcutAction.ReviewDocument, ShortcutAction.Rewrite, ShortcutAction.ReviewAtCaret, ShortcutAction.NextIssue,
            ShortcutAction.PreviousIssue, ShortcutAction.UndoInlineDismiss]
        : Enum.GetValues<ShortcutAction>();
    private Dictionary<ShortcutAction, ShortcutChord> overrides = [];

    public ShortcutChord? Default(ShortcutAction action) => action switch
    {
        ShortcutAction.Review => new(CtrlShift, reviewForQa ? 0x75u : 0x76u),
        ShortcutAction.ReviewDocument => null,
        ShortcutAction.PickSnippet => new(CtrlShift, 0x77),
        ShortcutAction.CreateSnippet => new(ShortcutModifiers.Alt | ShortcutModifiers.Shift, 'S'),
        ShortcutAction.Rewrite => new(CtrlShift, 0x78),
        ShortcutAction.ChatWithSelection => new(CtrlShift, 0x79),
        ShortcutAction.ReviewAtCaret => new(CtrlShift, 0x7a),
        ShortcutAction.NextIssue => new(CtrlShift, 0x74),
        ShortcutAction.PreviousIssue => new(CtrlShift, 0x73),
        ShortcutAction.UndoInlineDismiss => new(CtrlShift, 0x72),
        _ => throw new ArgumentOutOfRangeException(nameof(action)),
    };

    public ShortcutChord? Get(ShortcutAction action) => EffectiveChord(overrides, action);

    private ShortcutChord? EffectiveChord(Dictionary<ShortcutAction, ShortcutChord> settings, ShortcutAction action)
    {
        if (settings.TryGetValue(action, out var chord))
            return chord;
        var fallback = Default(action);
        // Preserve a user's existing binding if it already uses the new default.
        return action is (ShortcutAction.ReviewAtCaret or ShortcutAction.NextIssue or ShortcutAction.PreviousIssue or ShortcutAction.UndoInlineDismiss) &&
            fallback is { } added && settings.ContainsValue(added) ? null : fallback;
    }

    public bool Conflicts(ShortcutAction action, ShortcutChord chord) =>
        (!reviewForQa && chord == AlternateReview) || Actions.Any(other => other != action && Get(other) == chord);

    public void Load()
    {
        var saved = PreferenceFiles.Read<Dictionary<ShortcutAction, ShortcutChord>>(path) ?? [];
        var chords = Actions.Select(action => EffectiveChord(saved, action)).Where(chord => chord.HasValue).ToArray();
        if (saved.Any(entry => !Actions.Contains(entry.Key) || !entry.Value.IsSupported()) ||
            (!reviewForQa && saved.ContainsValue(AlternateReview)) ||
            chords.Distinct().Count() != chords.Length)
            throw new InvalidDataException("Invalid or conflicting keyboard shortcuts.");
        overrides = saved;
    }

    public void Save(ShortcutAction action, ShortcutChord? chord)
    {
        ShortcutChord? defaultChord = Default(action);
        if (!Actions.Contains(action) || (chord is { } chosen ? !chosen.IsSupported() || Conflicts(action, chosen) : defaultChord is not null))
            throw new ArgumentException("Invalid or conflicting keyboard shortcut.", nameof(chord));
        var updated = new Dictionary<ShortcutAction, ShortcutChord>(overrides);
        if (chord is { } custom && custom != defaultChord)
            updated[action] = custom;
        else
            updated.Remove(action);
        PreferenceFiles.Save(path, updated);
        overrides = updated;
    }
}

public enum ShortcutChange { Applied, InUse, Unavailable, NotSaved }

public sealed class ShortcutBindings(Func<int, ShortcutChord, ShortcutChange> register, Action<int> unregister) : IDisposable
{
    private readonly Dictionary<ShortcutAction, (int Id, ShortcutChord Chord)> active = [];
    private int nextId = 2;

    public ShortcutChord? Active(ShortcutAction action) => active.TryGetValue(action, out var binding) ? binding.Chord : null;

    public ShortcutAction? ActionFor(int id)
    {
        foreach (var entry in active)
        {
            if (entry.Value.Id == id)
                return entry.Key;
        }
        return null;
    }

    public ShortcutChange Change(ShortcutAction action, ShortcutChord? chord, Func<bool> save)
    {
        if (chord is not { } requested)
        {
            if (!save())
                return ShortcutChange.NotSaved;
            if (active.Remove(action, out var removed))
                unregister(removed.Id);
            return ShortcutChange.Applied;
        }

        bool replacing = active.TryGetValue(action, out var previous);
        if (replacing && previous.Chord == requested)
            return save() ? ShortcutChange.Applied : ShortcutChange.NotSaved;

        while (active.Values.Any(binding => binding.Id == nextId))
            AdvanceId();
        int id = nextId;
        AdvanceId();
        ShortcutChange result = register(id, requested);
        if (result != ShortcutChange.Applied)
            return result;

        bool saved = false;
        try
        {
            saved = save();
            if (!saved)
                return ShortcutChange.NotSaved;
            active[action] = (id, requested);
            if (replacing)
                unregister(previous.Id);
            return ShortcutChange.Applied;
        }
        finally
        {
            if (!saved)
                unregister(id);
        }
    }

    private void AdvanceId() => nextId = nextId == 0xbfff ? 2 : nextId + 1;

    public void Dispose()
    {
        foreach (var binding in active.Values)
            unregister(binding.Id);
        active.Clear();
    }
}
