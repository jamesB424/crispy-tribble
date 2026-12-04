namespace EventTriage.Core.Models;

/// <summary>Severity of a known-culprit rule. Drives the red/amber/green dashboard.</summary>
public enum RuleSeverity
{
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4,
}

public enum StatusColor
{
    Green,
    Amber,
    Red,
}
