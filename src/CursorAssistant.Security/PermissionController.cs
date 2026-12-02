using CursorAssistant.Core;
using CursorAssistant.Core.Actions;
using CursorAssistant.Security.Applications;
using CursorAssistant.Security.Paths;
using CursorAssistant.Security.Policy;
using CursorAssistant.Security.Tools;
using CursorAssistant.Security.Urls;

namespace CursorAssistant.Security;

public enum DecisionOutcome
{
    Allowed,
    RequiresConfirmation,
    Denied,
}

public enum DenialKind
{
    None,
    EmergencyStop,
    UnknownTool,
    ToolDisabled,
    InvalidArguments,
    SelfProtection,
    SensitiveLocation,
    OutsideAllowedScope,
    BlockedApplication,
    UnsafeUrl,
    ModeTooLow,
    ObservationPaused,
}

/// <summary>The state outside the request that a decision depends on, supplied by trusted code.</summary>
public readonly record struct PermissionContext(OperatingMode Mode, bool EmergencyStopEngaged, bool ObservationEnabled);

public sealed record PermissionDecision(
    DecisionOutcome Outcome,
    DenialKind Denial,
    string Reason,
    ToolDescriptor? Tool,
    IReadOnlyDictionary<string, string> NormalizedArguments,
    string? Summary)
{
    private static readonly IReadOnlyDictionary<string, string> NoArguments = new Dictionary<string, string>();

    internal static PermissionDecision Deny(DenialKind denial, string reason, ToolDescriptor? tool = null) =>
        new(DecisionOutcome.Denied, denial, reason, tool, NoArguments, null);
}

/// <summary>
/// Decides every action request against the compiled tool catalog and the effective policy. It has
/// no side effects and holds no mutable state, so the same request in the same context always gets
/// the same answer.
/// </summary>
public sealed class PermissionController
{
    public PermissionController(SecurityPolicy policy, IPathResolver resolver)
    {
        Policy = policy;
        Paths = new PathGuard(resolver, policy.ReadRoots, policy.WriteRoots, policy.DeniedRoots, policy.ProtectedRoots);
        Urls = new UrlGuard(policy.AllowedUrlSchemes, policy.AllowPrivateNetworkUrls);
        Applications = new ApplicationGuard(
            policy.AllowedApplications,
            policy.BlockedApplications,
            policy.PrivateApplications,
            policy.InteractiveApplications,
            policy.LaunchInstalledApplications,
            policy.AlwaysAskApplications);
    }

    public SecurityPolicy Policy { get; }

    public PathGuard Paths { get; }

    public UrlGuard Urls { get; }

    public ApplicationGuard Applications { get; }

    public PermissionDecision Evaluate(ActionRequest request, PermissionContext context)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (context.EmergencyStopEngaged)
        {
            return PermissionDecision.Deny(DenialKind.EmergencyStop, "The emergency stop is engaged. Only the user can resume.");
        }

        if (!ToolCatalog.TryGet(request.ToolName, out ToolDescriptor tool))
        {
            return PermissionDecision.Deny(DenialKind.UnknownTool, $"There is no tool named '{Truncate(request.ToolName)}'.");
        }

        if (!Policy.EnabledTools.Contains(tool.Name))
        {
            return PermissionDecision.Deny(DenialKind.ToolDisabled, $"'{tool.Name}' is disabled by the user's policy.", tool);
        }

        // Arguments and resources come before the mode check so that something that can never be
        // allowed is never reported as "allowed in a higher mode".
        PermissionDecision? argumentDenial = ValidateArguments(request, tool, out Dictionary<string, string> normalized);
        if (argumentDenial is not null)
        {
            return argumentDenial;
        }

        OperatingMode effectiveMode = OperatingModeExtensions.Min(context.Mode, Policy.MaximumMode);
        if (effectiveMode < tool.MinimumMode)
        {
            return PermissionDecision.Deny(
                DenialKind.ModeTooLow,
                $"'{tool.Name}' needs {tool.MinimumMode.DisplayName()} mode, but the assistant is in {effectiveMode.DisplayName()} mode. Only the user can change the mode.",
                tool);
        }

        // Operating apps depends on reading them, so pausing screen awareness pauses that too.
        if (tool.Category is ToolCategory.Observation or ToolCategory.Input or ToolCategory.WindowManagement && !context.ObservationEnabled)
        {
            return PermissionDecision.Deny(
                DenialKind.ObservationPaused,
                tool.Category == ToolCategory.Observation
                    ? "The user has paused screen awareness."
                    : "The user has paused screen awareness, which also pauses operating apps.",
                tool);
        }

        bool needsConfirmation = RequiresConfirmation(tool.Risk, effectiveMode);

        string summary = tool.Summarize(normalized);
        return new PermissionDecision(
            needsConfirmation ? DecisionOutcome.RequiresConfirmation : DecisionOutcome.Allowed,
            DenialKind.None,
            needsConfirmation ? "The user must confirm this action." : "Allowed.",
            tool,
            normalized,
            summary);
    }

    /// <summary>
    /// Whether an action at this risk needs the user's approval in this mode. Destructive actions
    /// always do; sensitive ones do unless the policy auto-approves them in Operator mode.
    /// </summary>
    public bool RequiresConfirmation(RiskLevel risk, OperatingMode mode) => risk switch
    {
        RiskLevel.ReadOnly or RiskLevel.Reversible => false,
        RiskLevel.Sensitive => !(OperatingModeExtensions.Min(mode, Policy.MaximumMode) == OperatingMode.Operator && Policy.AutoApproveSensitiveInOperatorMode),
        _ => true,
    };

    private PermissionDecision? ValidateArguments(ActionRequest request, ToolDescriptor tool, out Dictionary<string, string> normalized)
    {
        normalized = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (string name in request.Arguments.Keys)
        {
            if (tool.FindArgument(name) is null)
            {
                return PermissionDecision.Deny(DenialKind.InvalidArguments, $"'{tool.Name}' has no argument named '{Truncate(name)}'.", tool);
            }
        }

        foreach (ArgumentSpec spec in tool.Arguments)
        {
            if (!request.Arguments.TryGetValue(spec.Name, out string? value) || value is null)
            {
                if (spec.Required)
                {
                    return PermissionDecision.Deny(DenialKind.InvalidArguments, $"'{tool.Name}' requires the argument '{spec.Name}'.", tool);
                }

                continue;
            }

            if (value.Length > spec.MaxLength)
            {
                return PermissionDecision.Deny(DenialKind.InvalidArguments, $"The argument '{spec.Name}' is longer than {spec.MaxLength} characters.", tool);
            }

            switch (spec.Resource)
            {
                case ResourceKind.FilePath:
                    PathCheck path = Paths.Check(value, spec.Access);
                    if (!path.IsAllowed)
                    {
                        DenialKind kind = path.Denial switch
                        {
                            PathDenial.SelfProtection => DenialKind.SelfProtection,
                            PathDenial.Sensitive => DenialKind.SensitiveLocation,
                            PathDenial.OutsideScope => DenialKind.OutsideAllowedScope,
                            _ => DenialKind.InvalidArguments,
                        };
                        return PermissionDecision.Deny(kind, path.Reason, tool);
                    }

                    normalized[spec.Name] = path.CanonicalPath!;
                    break;

                case ResourceKind.Url:
                    UrlCheck url = Urls.Check(value);
                    if (!url.IsAllowed)
                    {
                        return PermissionDecision.Deny(DenialKind.UnsafeUrl, url.Reason, tool);
                    }

                    normalized[spec.Name] = url.NormalizedUrl!;
                    break;

                case ResourceKind.Application:
                    ApplicationCheck app = Applications.CheckLaunch(value);
                    if (!app.IsAllowed)
                    {
                        return PermissionDecision.Deny(DenialKind.BlockedApplication, app.Reason, tool);
                    }

                    normalized[spec.Name] = app.Name!;
                    break;

                default:
                    if (value.Any(c => char.IsControl(c) && c is not '\n' and not '\r' and not '\t'))
                    {
                        return PermissionDecision.Deny(DenialKind.InvalidArguments, $"The argument '{spec.Name}' contains control characters.", tool);
                    }

                    if (spec.AllowedValues is { } allowed)
                    {
                        string? match = allowed.FirstOrDefault(a => string.Equals(a, value.Trim(), StringComparison.OrdinalIgnoreCase));
                        if (match is null)
                        {
                            return PermissionDecision.Deny(DenialKind.InvalidArguments, $"The argument '{spec.Name}' must be one of: {string.Join(", ", allowed)}.", tool);
                        }

                        normalized[spec.Name] = match;
                        break;
                    }

                    normalized[spec.Name] = value;
                    break;
            }
        }

        return null;
    }

    private static string Truncate(string? value) =>
        value is null ? string.Empty : value.Length <= 64 ? value : value[..64] + "...";
}
