using CommunityToolkit.Mvvm.ComponentModel;
using EventTriage.Core.Analysis;
using EventTriage.Core.Export;
using EventTriage.Core.Models;

namespace EventTriage.App.ViewModels;

/// <summary>One source in the grouped list.</summary>
public sealed partial class GroupViewModel : ObservableObject
{
    private readonly Action<EventViewModel> _onSelected;

    public GroupViewModel(EventGroup group, IReadOnlyList<EventViewModel> visibleEvents, Action<EventViewModel> onSelected)
    {
        Model = group;
        Events = visibleEvents;
        _onSelected = onSelected;
    }

    public EventGroup Model { get; }
    public IReadOnlyList<EventViewModel> Events { get; }

    public string Source => Model.Source;
    public int TotalCount => Model.Count;
    public int VisibleCount => Events.Count;
    public string CountText => VisibleCount == TotalCount ? $"{TotalCount}" : $"{VisibleCount} of {TotalCount}";
    public string LastSeenText => Format.Timestamp(Model.LastSeen);
    public string HighestLevelText => Model.HighestLevel.ToDisplay();
    public EventLevelKind HighestLevel => Model.HighestLevel;

    /// <summary>Alias so the shared level colouring style works for group rows too.</summary>
    public EventLevelKind Level => Model.HighestLevel;
    public string LogsText => string.Join(", ", Model.Logs);
    public IReadOnlyList<string> Categories => Model.Categories;
    public bool IsFlagged => Model.IsFlagged;
    public bool IsAllIgnored => Model.IsAllIgnored;
    public StatusColor FlagStatus => TriageAnalyzer.StatusFor(Model.HighestRuleSeverity);

    [ObservableProperty]
    private bool _isExpanded;

    [ObservableProperty]
    private EventViewModel? _selectedEvent;

    partial void OnSelectedEventChanged(EventViewModel? value)
    {
        if (value is not null) _onSelected(value);
    }
}
