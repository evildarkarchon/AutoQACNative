using System.Globalization;
using System.Reflection;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Reporting;

/// <summary>
/// Formats Cleaning Report entries as LOOT v0.29 YAML snippets in Masterlist PR or Userlist-safe
/// flavor while enforcing strict status-aware dirty/clean emission rules.
/// </summary>
public sealed class LootYamlReportFormatter : ILootYamlReportFormatter
{
    private const string RepositoryUrl = "https://github.com/evildarkarchon/AutoQACNative";
    private const string DryRunComment = "# Dry Run — run Live Clean for post-clean CRC";
    private const string UnrepairedUdrComment = "# Clean entry omitted: un-repaired UDR warnings remain; manual review required";

    public LootYamlPluginFormatResult FormatPlugin(
        PluginCleaningResult result,
        CleaningMode mode,
        LootYamlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(result);
        options ??= new LootYamlReportOptions();

        switch (result.Status)
        {
            case CleaningStatus.Skipped:
                return Ineligible(result.Plugin, "Plugin was skipped and cannot generate LOOT cleaning metadata.");
            case CleaningStatus.Failed:
                return Ineligible(result.Plugin, "Plugin cleaning failed and cannot generate LOOT cleaning metadata.");
            case CleaningStatus.Cancelled:
                return Ineligible(result.Plugin, "Plugin cleaning was cancelled and cannot generate LOOT cleaning metadata.");
            case CleaningStatus.NotRun:
                return Ineligible(result.Plugin, "Plugin was not run and cannot generate LOOT cleaning metadata.");
        }

        var hasResidualNav = result.DeletedNavmeshCount > 0;
        var hasUnrepairedUdr = HasUnrepairedUdrWarnings(result);
        var version = ResolveVersion(options.AppVersion);
        var isDryRun = mode == CleaningMode.DryRun || result.Status == CleaningStatus.WouldClean;

        if (isDryRun)
        {
            return FormatDryRunPlugin(result, options.Flavor, version, hasResidualNav, hasUnrepairedUdr);
        }

        return result.Status switch
        {
            CleaningStatus.Cleaned => FormatLiveCleanedPlugin(result, options.Flavor, version, hasResidualNav, hasUnrepairedUdr),
            CleaningStatus.AlreadyClean => FormatLiveAlreadyCleanPlugin(result, options.Flavor, version, hasResidualNav, hasUnrepairedUdr),
            _ => Ineligible(result.Plugin, $"Unsupported cleaning status '{result.Status}' for LOOT YAML export.")
        };
    }

    public LootYamlRunFormatResult FormatRun(
        CleaningRunReport report,
        LootYamlReportOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(report);
        options ??= new LootYamlReportOptions();

        var included = new List<PluginKey>();
        var omitted = new List<LootYamlPluginFormatResult>();
        var eligibleSnippets = new List<string>();

        foreach (var result in report.Results)
        {
            var formatted = FormatPlugin(result, report.Mode, options);
            if (formatted.IsEligible && !string.IsNullOrEmpty(formatted.Yaml))
            {
                included.Add(result.Plugin);
                eligibleSnippets.Add(formatted.Yaml);
            }
            else
            {
                omitted.Add(formatted);
            }
        }

        if (eligibleSnippets.Count == 0)
        {
            return new LootYamlRunFormatResult
            {
                HasEntries = false,
                Yaml = "plugins: []\n",
                IncludedPlugins = included,
                OmittedPlugins = omitted
            };
        }

        var sb = new StringBuilder(512);
        sb.Append("plugins:\n");

        foreach (var snippet in eligibleSnippets)
        {
            AppendIndentedBlock(sb, snippet, "  ");
        }

        return new LootYamlRunFormatResult
        {
            HasEntries = true,
            Yaml = sb.ToString(),
            IncludedPlugins = included,
            OmittedPlugins = omitted
        };
    }

    private static LootYamlPluginFormatResult FormatLiveCleanedPlugin(
        PluginCleaningResult result,
        LootYamlFlavor flavor,
        string version,
        bool hasResidualNav,
        bool hasUnrepairedUdr)
    {
        if (!result.PreCleanCrc32.HasValue)
        {
            return Ineligible(result.Plugin, "Pre-clean CRC-32 is unavailable for LOOT YAML generation.");
        }

        var needsPostCleanCrc = !hasUnrepairedUdr || hasResidualNav;
        if (needsPostCleanCrc && !result.PostCleanCrc32.HasValue)
        {
            return Ineligible(result.Plugin, "Post-clean CRC-32 is unavailable for LOOT YAML generation.");
        }

        var sb = new StringBuilder(256);
        AppendPluginNameHeader(sb, result.Plugin);
        sb.Append("  dirty:\n");

        AppendDirtyEntry(
            sb,
            flavor,
            result.PreCleanCrc32.Value,
            version,
            result.ItmCount,
            result.UdrCount,
            result.DeletedNavmeshCount,
            hasUnrepairedUdr);

        if (hasResidualNav)
        {
            if (result.PostCleanCrc32!.Value != result.PreCleanCrc32.Value)
            {
                AppendDirtyEntry(
                    sb,
                    flavor,
                    result.PostCleanCrc32.Value,
                    version,
                    itm: 0,
                    udr: 0,
                    nav: result.DeletedNavmeshCount);
            }

            if (hasUnrepairedUdr)
            {
                sb.Append("  ").Append(UnrepairedUdrComment).Append('\n');
            }
        }
        else if (hasUnrepairedUdr)
        {
            sb.Append("  ").Append(UnrepairedUdrComment).Append('\n');
        }
        else
        {
            sb.Append("  clean:\n");
            AppendCleanEntry(sb, result.PostCleanCrc32!.Value, version);
        }

        return Eligible(result.Plugin, sb.ToString());
    }

    private static LootYamlPluginFormatResult FormatLiveAlreadyCleanPlugin(
        PluginCleaningResult result,
        LootYamlFlavor flavor,
        string version,
        bool hasResidualNav,
        bool hasUnrepairedUdr)
    {
        if (!result.PreCleanCrc32.HasValue)
        {
            return Ineligible(result.Plugin, "Pre-clean CRC-32 is unavailable for LOOT YAML generation.");
        }

        var sb = new StringBuilder(200);
        AppendPluginNameHeader(sb, result.Plugin);

        if (!hasResidualNav && !hasUnrepairedUdr)
        {
            sb.Append("  clean:\n");
            AppendCleanEntry(sb, result.PreCleanCrc32.Value, version);
            return Eligible(result.Plugin, sb.ToString());
        }

        sb.Append("  dirty:\n");
        AppendDirtyEntry(
            sb,
            flavor,
            result.PreCleanCrc32.Value,
            version,
            result.ItmCount,
            result.UdrCount,
            result.DeletedNavmeshCount,
            hasUnrepairedUdr);

        if (hasUnrepairedUdr)
        {
            sb.Append("  ").Append(UnrepairedUdrComment).Append('\n');
        }

        return Eligible(result.Plugin, sb.ToString());
    }

    private static LootYamlPluginFormatResult FormatDryRunPlugin(
        PluginCleaningResult result,
        LootYamlFlavor flavor,
        string version,
        bool hasResidualNav,
        bool hasUnrepairedUdr)
    {
        if (result.Status == CleaningStatus.AlreadyClean
            && !hasResidualNav
            && !hasUnrepairedUdr
            && result.ItmCount == 0
            && result.UdrCount == 0)
        {
            return Ineligible(
                result.Plugin,
                "Dry Run cannot emit a LOOT clean entry; run Live Clean to certify this Plugin as clean.");
        }

        if (!result.PreCleanCrc32.HasValue)
        {
            return Ineligible(result.Plugin, "Pre-clean CRC-32 is unavailable for LOOT YAML generation.");
        }

        var sb = new StringBuilder(256);
        AppendPluginNameHeader(sb, result.Plugin);
        sb.Append("  ").Append(DryRunComment).Append('\n');
        sb.Append("  dirty:\n");

        AppendDirtyEntry(
            sb,
            flavor,
            result.PreCleanCrc32.Value,
            version,
            result.ItmCount,
            result.UdrCount,
            result.DeletedNavmeshCount,
            hasUnrepairedUdr);

        if (hasUnrepairedUdr)
        {
            sb.Append("  ").Append(UnrepairedUdrComment).Append('\n');
        }

        return Eligible(result.Plugin, sb.ToString());
    }

    private static void AppendPluginNameHeader(StringBuilder sb, PluginKey plugin)
    {
        sb.Append("- name: '")
            .Append(EscapeYamlSingleQuoted(plugin.FileName))
            .Append("'\n");
    }

    private static void AppendDirtyEntry(
        StringBuilder sb,
        LootYamlFlavor flavor,
        uint crc32,
        string version,
        int itm,
        int udr,
        int nav,
        bool hasUnrepairedUdr = false)
    {
        var crcHex = FormatCrc(crc32);
        var utilValue = $"[AutoQACNative v{version}]({RepositoryUrl})";

        if (flavor == LootYamlFlavor.MasterlistPr)
        {
            var requiresManualFix = nav > 0 || (hasUnrepairedUdr && itm == 0 && udr == 0);
            var anchor = requiresManualFix ? "*reqManualFix" : "*quickClean";
            sb.Append("    - <<: ").Append(anchor).Append('\n');
            sb.Append("      crc: ").Append(crcHex).Append('\n');
        }
        else
        {
            sb.Append("    - crc: ").Append(crcHex).Append('\n');
        }

        sb.Append("      util: '").Append(EscapeYamlSingleQuoted(utilValue)).Append("'\n");

        if (itm > 0)
        {
            sb.Append("      itm: ").Append(itm.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (udr > 0)
        {
            sb.Append("      udr: ").Append(udr.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }

        if (nav > 0)
        {
            sb.Append("      nav: ").Append(nav.ToString(CultureInfo.InvariantCulture)).Append('\n');
        }
    }

    private static void AppendCleanEntry(StringBuilder sb, uint crc32, string version)
    {
        var crcHex = FormatCrc(crc32);
        var utilValue = $"AutoQACNative v{version}";

        sb.Append("    - crc: ").Append(crcHex).Append('\n');
        sb.Append("      util: '").Append(EscapeYamlSingleQuoted(utilValue)).Append("'\n");
    }

    private static void AppendIndentedBlock(StringBuilder sb, string block, string indent)
    {
        var start = 0;
        while (start < block.Length)
        {
            var newlineIndex = block.IndexOf('\n', start);
            var lineLength = newlineIndex >= 0 ? newlineIndex - start : block.Length - start;
            if (lineLength > 0)
            {
                sb.Append(indent).Append(block, start, lineLength).Append('\n');
            }

            if (newlineIndex < 0)
            {
                break;
            }

            start = newlineIndex + 1;
        }
    }

    private static bool HasUnrepairedUdrWarnings(PluginCleaningResult result)
    {
        foreach (var warning in result.Warnings)
        {
            if (warning.Category is CleaningWarningCategory.UnundeletableUdr
                or CleaningWarningCategory.LocalizedMapMarkerSkipped)
            {
                return true;
            }
        }

        return false;
    }

    private static string FormatCrc(uint crc32)
        => $"0x{crc32.ToString("X8", CultureInfo.InvariantCulture)}";

    private static string EscapeYamlSingleQuoted(string value)
        => value
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", " ", StringComparison.Ordinal)
            .Replace("'", "''", StringComparison.Ordinal);

    private static string ResolveVersion(string? configuredVersion)
    {
        if (!string.IsNullOrWhiteSpace(configuredVersion))
        {
            return configuredVersion.Trim().TrimStart('v', 'V');
        }

        var assembly = typeof(LootYamlReportFormatter).Assembly;
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            var plusIndex = informational.IndexOf('+');
            return (plusIndex > 0 ? informational[..plusIndex] : informational).TrimStart('v', 'V');
        }

        var version = assembly.GetName().Version;
        return version is not null ? version.ToString(3) : "0.0.0";
    }

    private static LootYamlPluginFormatResult Eligible(PluginKey plugin, string yaml) => new()
    {
        Plugin = plugin,
        IsEligible = true,
        Yaml = yaml,
        IneligibleReason = null
    };

    private static LootYamlPluginFormatResult Ineligible(PluginKey plugin, string reason) => new()
    {
        Plugin = plugin,
        IsEligible = false,
        Yaml = null,
        IneligibleReason = reason
    };
}
