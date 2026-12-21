namespace CrossMacro.Core.Models.Automation.TextExpansion;

/// <summary>
/// A typed trigger that inserts replacement text or starts a macro.
/// </summary>
public class TextExpansionEntry
{
    /// <summary>
    /// The trigger text that will be replaced (e.g., ":mail")
    /// </summary>
    public string Trigger { get; set; } = string.Empty;

    /// <summary>
    /// The replacement text that will be inserted (e.g., "example@email.com")
    /// </summary>
    public string Replacement { get; set; } = string.Empty;

    /// <summary>When set, play this macro instead of inserting text.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? MacroFilePath { get; set; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool RunsMacro => MacroFilePath is not null;

    /// <summary>
    /// Whether this expansion is currently enabled
    /// </summary>
    public bool IsEnabled { get; set; } = true;

    /// <summary>
    /// The method used to paste the replacement text
    /// </summary>
    public PasteMethod Method { get; set; } = PasteMethod.CtrlV;

    /// <summary>
    /// The strategy used to insert the replacement text
    /// </summary>
    public TextInsertionMode InsertionMode { get; set; } = TextInsertionMode.Paste;

    /// <summary>
    /// The direct typing method used when <see cref="InsertionMode"/> is <see cref="TextInsertionMode.DirectTyping"/>.
    /// </summary>
    public DirectTypingMethod DirectTypingMethod { get; set; } = DirectTypingMethod.FastBatch;

    /// <summary>
    /// Creates a new text expansion
    /// </summary>
    public TextExpansionEntry() { /* Empty */ }

    /// <summary>
    /// Creates a new text expansion with the specified trigger and replacement
    /// </summary>
    public TextExpansionEntry(
        string trigger,
        string replacement,
        bool isEnabled = true,
        PasteMethod method = PasteMethod.CtrlV,
        TextInsertionMode insertionMode = TextInsertionMode.Paste,
        DirectTypingMethod directTypingMethod = DirectTypingMethod.FastBatch)
    {
        Trigger = trigger;
        Replacement = replacement;
        IsEnabled = isEnabled;
        Method = method;
        InsertionMode = insertionMode;
        DirectTypingMethod = directTypingMethod;
    }
}
