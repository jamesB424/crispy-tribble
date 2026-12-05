namespace EventTriage.App.ViewModels;

/// <summary>A drop-down option: the value and the words shown for it (the combo box template shows ToString()).</summary>
public sealed record Choice<T>(T Value, string Label)
{
    public override string ToString() => Label;
}
