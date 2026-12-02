namespace CursorAssistant.Core.Actions;

/// <summary>How much harm an action can do if it is wrong.</summary>
public enum RiskLevel
{
    /// <summary>Observes or presents; changes nothing.</summary>
    ReadOnly = 0,

    /// <summary>Changes something the user can trivially undo (for example, opening a page).</summary>
    Reversible = 1,

    /// <summary>Changes state or launches software; undo may take effort.</summary>
    Sensitive = 2,

    /// <summary>Deletes, overwrites, or otherwise loses data. Always confirmed.</summary>
    Destructive = 3,
}

public enum ToolCategory
{
    Presentation,
    Observation,
    Browser,

    /// <summary>Web search and reading through the user's search provider. Never looks at the screen.</summary>
    Research,
    Application,
    Input,
    WindowManagement,
    FileSystem,
}

/// <summary>The kind of resource an argument names, which decides how it is validated.</summary>
public enum ResourceKind
{
    FilePath,
    Url,
    Application,
}

public enum AccessKind
{
    Read,
    Write,
}

/// <summary>Declares one argument of a tool.</summary>
/// <param name="Name">Exact argument name.</param>
/// <param name="Description">Shown to the model and in confirmations.</param>
/// <param name="Required">Whether the argument must be supplied.</param>
/// <param name="Resource">If set, the value is validated and canonicalized by the matching guard.</param>
/// <param name="Access">For paths: whether the tool reads or writes.</param>
/// <param name="MaxLength">Upper bound on the raw value length.</param>
/// <param name="Sensitive">If true the value is never written to logs, only its length and hash.</param>
/// <param name="AllowedValues">If set, the value must be one of these (case-insensitive) and is normalized to the listed spelling.</param>
public sealed record ArgumentSpec(
    string Name,
    string Description,
    bool Required = true,
    ResourceKind? Resource = null,
    AccessKind Access = AccessKind.Read,
    int MaxLength = 2048,
    bool Sensitive = false,
    IReadOnlyList<string>? AllowedValues = null);

/// <summary>
/// A tool the agent may request. Descriptors are compiled into the trusted catalog; the agent cannot
/// add or change them.
/// </summary>
/// <param name="SummaryTemplate">Human-readable action with <c>{argument}</c> placeholders, used in
/// confirmations and the audit log.</param>
public sealed record ToolDescriptor(
    string Name,
    string Description,
    ToolCategory Category,
    OperatingMode MinimumMode,
    RiskLevel Risk,
    IReadOnlyList<ArgumentSpec> Arguments,
    string SummaryTemplate)
{
    public ArgumentSpec? FindArgument(string name)
    {
        foreach (ArgumentSpec spec in Arguments)
        {
            if (string.Equals(spec.Name, name, StringComparison.Ordinal))
            {
                return spec;
            }
        }

        return null;
    }

    public string Summarize(IReadOnlyDictionary<string, string> arguments)
    {
        string text = SummaryTemplate;
        foreach (ArgumentSpec spec in Arguments)
        {
            string value = arguments.TryGetValue(spec.Name, out string? v) ? v : string.Empty;
            if (spec.Sensitive)
            {
                value = $"<{value.Length} characters>";
            }
            else if (value.Length > 160)
            {
                value = string.Concat(value.AsSpan(0, 157), "...");
            }

            text = text.Replace("{" + spec.Name + "}", value, StringComparison.Ordinal);
        }

        return text;
    }
}
