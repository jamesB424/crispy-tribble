using System.Xml;
using System.Xml.Linq;
using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>One event row and the detail pane.</summary>
public sealed class EventViewModel(TriageEvent model) : CommunityToolkit.Mvvm.ComponentModel.ObservableObject
{
    private bool _isNewKind;

    /// <summary>Happened after the saved baseline and is a kind of event/issue the baseline never saw.</summary>
    public bool IsNewKind
    {
        get => _isNewKind;
        set => SetProperty(ref _isNewKind, value);
    }

    private string? _prettyXml;

    public TriageEvent Model { get; } = model;

    public string TimeText => Format.Timestamp(Model.TimeCreated);
    public DateTime Time => Model.TimeCreated;
    public int EventId => Model.EventId;
    public string Log => Model.LogName;
    public string Source => Model.DisplaySource;
    public string Provider => Model.ProviderName;
    public string Computer => Model.MachineName;
    public string LevelText => Model.Level.ToDisplay();
    public EventLevelKind Level => Model.Level;
    public string ShortMessage => Model.ShortMessage;
    public string Message => Model.Message;

    public bool IsFlagged => Model.Flag is not null;
    public bool IsIgnored => Model.Ignored is not null;
    public string? IgnoreReason => Model.Ignored?.Reason;
    public string? FlagTitle => Model.Flag?.Title;
    public string? Category => Model.Flag?.Category;
    public string? Explanation => Model.Flag?.Explanation;
    public string? Fix => Model.Flag?.Rule.Fix;
    public string? Details => Model.Flag?.Details;
    public string? SeverityText => Model.Flag?.Severity.ToString();
    public StatusColor FlagStatus => TriageAnalyzer.StatusFor(Model.Flag?.Severity);

    /// <summary>Indented XML, computed on first view.</summary>
    public string PrettyXml => _prettyXml ??= Indent(Model.Xml);

    private static string Indent(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml)) return "(no XML available)";
        try
        {
            return XDocument.Parse(xml).ToString();
        }
        catch (XmlException)
        {
            return xml; // malformed: show it raw rather than nothing
        }
    }

    /// <summary>Case-insensitive search across the fields a tech would type.</summary>
    public bool Matches(string term) =>
        Contains(Model.DisplaySource, term) || Contains(Model.ProviderName, term) || Contains(Model.LogName, term) ||
        Model.EventId.ToString() == term || Contains(LevelText, term) || Contains(Model.Message, term) ||
        Contains(Model.Flag?.Title, term) || Contains(Model.Flag?.Category, term) || Contains(Model.Flag?.Details, term) ||
        (IsIgnored && Contains("harmless", term));

    private static bool Contains(string? haystack, string term) =>
        haystack is not null && haystack.Contains(term, StringComparison.OrdinalIgnoreCase);
}
