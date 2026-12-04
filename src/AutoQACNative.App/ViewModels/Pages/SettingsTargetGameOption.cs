using AutoQACNative.Core.Domain;

namespace AutoQACNative.App.ViewModels.Pages;

/// <summary>
/// Target Game selector item displayed in Settings -> Paths &amp; Output.
/// </summary>
public sealed record SettingsTargetGameOption(TargetGame Game, string DisplayName)
{
    public override string ToString() => DisplayName;
}
