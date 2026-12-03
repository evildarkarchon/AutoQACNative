namespace AutoQACNative.App.ViewModels;

/// <summary>
/// The 5 canonical top-level sections of the AutoQACNative Split Workbench NavigationView rail.
/// </summary>
public enum NavigationSection
{
    Clean = 0,
    Report = 1,
    Backups = 2,
    SkipList = 3,
    Settings = 4
}

/// <summary>
/// Metadata describing a top-level navigation rail destination, including its keyboard shortcut hint and UIA label.
/// </summary>
public sealed record NavigationItemDescriptor(
    NavigationSection Section,
    string Label,
    string ShortcutHint,
    string AutomationName)
{
    public string TooltipText => $"{Label} ({ShortcutHint})";

    public static IReadOnlyList<NavigationItemDescriptor> All { get; } =
    [
        new NavigationItemDescriptor(NavigationSection.Clean, "Clean", "Ctrl+1", "Clean — Cleaning Queue"),
        new NavigationItemDescriptor(NavigationSection.Report, "Report", "Ctrl+2", "Report — Cleaning Report"),
        new NavigationItemDescriptor(NavigationSection.Backups, "Backups", "Ctrl+3", "Backups"),
        new NavigationItemDescriptor(NavigationSection.SkipList, "Skip List", "Ctrl+4", "Skip List"),
        new NavigationItemDescriptor(NavigationSection.Settings, "Settings", "Ctrl+5", "Settings")
    ];
}
