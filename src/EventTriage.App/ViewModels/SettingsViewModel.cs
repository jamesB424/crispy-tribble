using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using EventTriage.App.Services;
using EventTriage.Core.Export;

namespace EventTriage.App.ViewModels;

/// <summary>The Settings dialog: report branding, text size, contrast and the ticket format.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IUiServices _ui;

    public SettingsViewModel(UserSettings settings, IUiServices ui)
    {
        _ui = ui;
        _companyName = settings.CompanyName ?? "";
        _logoPath = settings.LogoPath ?? "";
        _zoomPercent = settings.ZoomPercent ?? 100;
        _highContrast = settings.HighContrast ?? false;
        _ticketFormat = Enum.TryParse<TicketFormat>(settings.TicketFormat, out var f) ? f : TicketFormat.Plain;
    }

    [ObservableProperty]
    private string _companyName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LogoWarning))]
    private string _logoPath;

    [ObservableProperty]
    private int _zoomPercent;

    [ObservableProperty]
    private bool _highContrast;

    [ObservableProperty]
    private TicketFormat _ticketFormat;

    public IReadOnlyList<Choice<int>> ZoomChoices { get; } =
        new[] { 80, 90, 100, 110, 125, 150, 175, 200 }.Select(z => new Choice<int>(z, $"{z}%")).ToList();

    public IReadOnlyList<Choice<TicketFormat>> TicketFormats { get; } =
        new[] { TicketFormat.Plain, TicketFormat.Markdown, TicketFormat.Short }.Select(f => new Choice<TicketFormat>(f, EventTriage.Core.Export.TicketFormats.Label(f))).ToList();

    /// <summary>Why the logo won't show, or null when it's fine (or empty).</summary>
    public string? LogoWarning
    {
        get
        {
            if (string.IsNullOrWhiteSpace(LogoPath)) return null;
            if (!File.Exists(LogoPath)) return "File not found.";
            if (new FileInfo(LogoPath).Length > ReportBranding.MaxLogoBytes) return "Too big: use an image up to 1 MB.";
            return ReportBranding.From(null, LogoPath).LogoDataUri is null ? "Use a png, jpg, gif, bmp or svg file." : null;
        }
    }

    [RelayCommand]
    private void BrowseLogo()
    {
        var path = _ui.PickOpenFile("Choose your logo", "Images (*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.svg)|*.png;*.jpg;*.jpeg;*.gif;*.bmp;*.svg");
        if (path is not null) LogoPath = path;
    }

    [RelayCommand]
    private void ClearLogo() => LogoPath = "";

    public void SaveTo(UserSettings settings)
    {
        settings.CompanyName = string.IsNullOrWhiteSpace(CompanyName) ? null : CompanyName.Trim();
        settings.LogoPath = string.IsNullOrWhiteSpace(LogoPath) ? null : LogoPath.Trim();
        settings.ZoomPercent = ZoomPercent;
        settings.HighContrast = HighContrast;
        settings.TicketFormat = TicketFormat.ToString();
        settings.Save();
    }
}
