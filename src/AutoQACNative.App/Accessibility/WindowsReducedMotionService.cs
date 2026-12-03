using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Threading;
using FluentAvalonia.Styling;

namespace AutoQACNative.App.Accessibility;

/// <summary>
/// Windows-aware <see cref="IReducedMotionService"/> querying <c>SPI_GETCLIENTAREAANIMATION</c>
/// and treating active High Contrast mode as reduced motion, with safe non-Windows fallback.
/// </summary>
public sealed class WindowsReducedMotionService : IReducedMotionService
{
    private readonly IReducedMotionPlatformProbe _probe;
    private readonly Lock _sync = new();

    private bool? _highContrastOverride;
    private bool _isSystemAnimationDisabled;
    private bool _isHighContrastActive;
    private bool _isReducedMotionEnabled;

    public WindowsReducedMotionService(IReducedMotionPlatformProbe? platformProbe = null)
    {
        _probe = platformProbe ?? new WindowsReducedMotionPlatformProbe();
        EvaluateState(raiseEvent: false);
    }

    public bool IsReducedMotionEnabled
    {
        get
        {
            lock (_sync)
            {
                return _isReducedMotionEnabled;
            }
        }
    }

    public bool IsSystemAnimationDisabled
    {
        get
        {
            lock (_sync)
            {
                return _isSystemAnimationDisabled;
            }
        }
    }

    public bool IsHighContrastActive
    {
        get
        {
            lock (_sync)
            {
                return _isHighContrastActive;
            }
        }
    }

    public event EventHandler<bool>? ReducedMotionChanged;

    public void Refresh() => EvaluateState(raiseEvent: true);

    public void SetHighContrastOverride(bool? isHighContrast)
    {
        lock (_sync)
        {
            _highContrastOverride = isHighContrast;
        }

        EvaluateState(raiseEvent: true);
    }

    private void EvaluateState(bool raiseEvent)
    {
        var osAnimationDisabled = _probe.IsOsAnimationDisabled();

        bool? hcOverride;
        lock (_sync)
        {
            hcOverride = _highContrastOverride;
        }

        var highContrast = hcOverride ?? _probe.IsOsHighContrastActive();
        var effective = osAnimationDisabled || highContrast;

        var changed = false;
        lock (_sync)
        {
            _isSystemAnimationDisabled = osAnimationDisabled;
            _isHighContrastActive = highContrast;
            if (_isReducedMotionEnabled != effective)
            {
                _isReducedMotionEnabled = effective;
                changed = true;
            }
        }

        if (raiseEvent && changed)
        {
            ReducedMotionChanged?.Invoke(this, effective);
        }
    }
}

/// <summary>
/// Default OS probe backed by Win32 <c>SystemParametersInfoW</c> on Windows and Avalonia theme/platform signals.
/// </summary>
public sealed class WindowsReducedMotionPlatformProbe : IReducedMotionPlatformProbe
{
    private const uint SpiGetHighContrast = 0x0042;
    private const uint SpiGetClientAreaAnimation = 0x1042;
    private const uint HcfHighContrastOn = 0x00000001;

    public bool IsOsAnimationDisabled()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        return SystemParametersInfoW(SpiGetClientAreaAnimation, 0, out int animationEnabled, 0)
            && animationEnabled == 0;
    }

    public bool IsOsHighContrastActive()
    {
        if (IsAvaloniaHighContrastActive())
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        var info = new HighContrastInfo
        {
            CbSize = (uint)Marshal.SizeOf<HighContrastInfo>()
        };

        return SystemParametersInfoW(SpiGetHighContrast, info.CbSize, ref info, 0)
            && (info.DwFlags & HcfHighContrastOn) != 0;
    }

    private static bool IsAvaloniaHighContrastActive()
    {
        var app = Application.Current;
        if (app is null || !Dispatcher.UIThread.CheckAccess())
        {
            return false;
        }

        if (app.ActualThemeVariant == FluentAvaloniaTheme.HighContrastTheme)
        {
            return true;
        }

        try
        {
            var colorValues = app.PlatformSettings?.GetColorValues();
            return colorValues?.ContrastPreference == ColorContrastPreference.High;
        }
        catch
        {
            return false;
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct HighContrastInfo
    {
        public uint CbSize;
        public uint DwFlags;
        public nint LpszDefaultScheme;
    }

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, out int pvParam, uint fWinIni);

    [DllImport("user32.dll", SetLastError = true, ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SystemParametersInfoW(uint uiAction, uint uiParam, ref HighContrastInfo pvParam, uint fWinIni);
}
