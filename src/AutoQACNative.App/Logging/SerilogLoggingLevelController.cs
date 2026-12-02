using AutoQACNative.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Serilog.Core;
using Serilog.Events;

namespace AutoQACNative.App.Logging;

/// <summary>
/// Live Serilog <see cref="LoggingLevelSwitch"/> controller switching between Information and Debug without restart.
/// </summary>
public sealed class SerilogLoggingLevelController : ILoggingLevelController
{
    public LoggingLevelSwitch LevelSwitch { get; }

    public SerilogLoggingLevelController(bool initialVerboseDiagnosticLogging = false)
    {
        LevelSwitch = new LoggingLevelSwitch(
            initialVerboseDiagnosticLogging ? LogEventLevel.Debug : LogEventLevel.Information);
    }

    public bool VerboseDiagnosticLogging
    {
        get => LevelSwitch.MinimumLevel <= LogEventLevel.Debug;
        set
        {
            var target = value ? LogEventLevel.Debug : LogEventLevel.Information;
            if (LevelSwitch.MinimumLevel == target)
            {
                return;
            }

            LevelSwitch.MinimumLevel = target;
            VerboseDiagnosticLoggingChanged?.Invoke(this, value);
        }
    }

    public LogLevel MinimumLevel => VerboseDiagnosticLogging ? LogLevel.Debug : LogLevel.Information;

    public event EventHandler<bool>? VerboseDiagnosticLoggingChanged;
}
