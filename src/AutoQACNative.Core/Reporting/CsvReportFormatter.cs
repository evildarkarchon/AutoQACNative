using System.Globalization;
using System.Text;
using AutoQACNative.Core.Abstractions;
using AutoQACNative.Core.Domain;

namespace AutoQACNative.Core.Reporting;

/// <summary>
/// Formats Cleaning Report affected-record findings as RFC 4180 CSV with CRLF line endings,
/// spreadsheet formula neutralization on untrusted text fields, and Excel-safe UTF-8 BOM export.
/// </summary>
public sealed class CsvReportFormatter : ICsvReportFormatter
{
    private const string Header = "Plugin,Status,Pass,Category,FormID,Signature,EditorID,Action,Detail";
    private const string CrLf = "\r\n";

    private static readonly char[] Rfc4180SpecialChars = [',', '"', '\r', '\n'];
    private static readonly UTF8Encoding Utf8WithBom = new(encoderShouldEmitUTF8Identifier: true);

    public string Format(CleaningRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        var sb = new StringBuilder(512);
        sb.Append(Header).Append(CrLf);

        foreach (var result in report.Results)
        {
            AppendPluginRows(sb, result);
        }

        return sb.ToString();
    }

    public string Format(PluginCleaningResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        var sb = new StringBuilder(256);
        sb.Append(Header).Append(CrLf);
        AppendPluginRows(sb, result);
        return sb.ToString();
    }

    public byte[] FormatUtf8Bom(CleaningRunReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return EncodeUtf8Bom(Format(report));
    }

    public byte[] FormatUtf8Bom(PluginCleaningResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return EncodeUtf8Bom(Format(result));
    }

    private static void AppendPluginRows(StringBuilder sb, PluginCleaningResult result)
    {
        if (result.Findings.Count == 0)
        {
            return;
        }

        var pluginField = FormatUntrustedField(result.Plugin.FileName);
        var statusField = EscapeRfc4180(result.Status.ToString());

        foreach (var finding in result.Findings)
        {
            var passField = finding.PassNumber.ToString(CultureInfo.InvariantCulture);
            var categoryField = finding.Category.ToString();
            var formIdField = finding.Record is not null
                ? finding.Record.FormId.ToString("X8", CultureInfo.InvariantCulture)
                : string.Empty;
            var signatureField = finding.Record is not null
                ? EscapeRfc4180(finding.Record.Signature)
                : string.Empty;
            var editorIdField = FormatUntrustedField(finding.Record?.EditorId);
            var actionField = finding.Action.ToString();
            var detailField = FormatUntrustedField(finding.Detail);

            sb.Append(pluginField).Append(',')
                .Append(statusField).Append(',')
                .Append(passField).Append(',')
                .Append(categoryField).Append(',')
                .Append(formIdField).Append(',')
                .Append(signatureField).Append(',')
                .Append(editorIdField).Append(',')
                .Append(actionField).Append(',')
                .Append(detailField).Append(CrLf);
        }
    }

    private static string FormatUntrustedField(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var neutralized = NeutralizeSpreadsheetFormula(value);
        return EscapeRfc4180(neutralized);
    }

    private static string NeutralizeSpreadsheetFormula(string value)
    {
        if (value.Length == 0)
        {
            return value;
        }

        return value[0] switch
        {
            '=' or '+' or '@' or '\t' or '\r' => "'" + value,
            '-' => IsPlainNegativeNumber(value) ? value : "'" + value,
            _ => value
        };
    }

    private static bool IsPlainNegativeNumber(string value)
    {
        if (value.Length < 2 || value[0] != '-')
        {
            return false;
        }

        var seenDot = false;
        var seenDigit = false;
        var seenDigitAfterDot = false;

        for (var i = 1; i < value.Length; i++)
        {
            var c = value[i];
            if (c is >= '0' and <= '9')
            {
                seenDigit = true;
                if (seenDot)
                {
                    seenDigitAfterDot = true;
                }
            }
            else if (c == '.' && !seenDot)
            {
                seenDot = true;
            }
            else
            {
                return false;
            }
        }

        return seenDigit && (!seenDot || seenDigitAfterDot);
    }

    private static string EscapeRfc4180(string field)
    {
        if (field.IndexOfAny(Rfc4180SpecialChars) < 0)
        {
            return field;
        }

        return "\"" + field.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
    }

    private static byte[] EncodeUtf8Bom(string csv)
    {
        var preamble = Utf8WithBom.GetPreamble();
        var bodyByteCount = Utf8WithBom.GetByteCount(csv);
        var buffer = new byte[preamble.Length + bodyByteCount];
        preamble.CopyTo(buffer, 0);
        Utf8WithBom.GetBytes(csv, 0, csv.Length, buffer, preamble.Length);
        return buffer;
    }
}
