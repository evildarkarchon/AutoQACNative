namespace AutoQACNative.Core.Domain;

/// <summary>
/// Lightweight, Mutagen-free identifier for a Bethesda Plugin (.esm, .esp, or .esl)
/// using case-insensitive filename semantics.
/// </summary>
public readonly record struct PluginKey : IComparable<PluginKey>
{
    public static PluginKey Null => default;

    public string Name { get; }
    public PluginType Type { get; }

    public bool IsNull => string.IsNullOrWhiteSpace(Name);

    public string Extension => Type switch
    {
        PluginType.Master => ".esm",
        PluginType.Light => ".esl",
        PluginType.Plugin => ".esp",
        _ => throw new ArgumentOutOfRangeException(nameof(Type), Type, "Unsupported plugin type.")
    };

    public string FileName => IsNull ? string.Empty : $"{Name}{Extension}";

    public PluginKey(string name, PluginType type)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException("Plugin name must not be empty or whitespace.", nameof(name));
        }

        if (ContainsPathSeparator(name))
        {
            throw new ArgumentException("Plugin name must not contain path separators.", nameof(name));
        }

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(nameof(type), type, "Unsupported plugin type.");
        }

        Name = name;
        Type = type;
    }

    public static PluginKey Parse(string fileName)
    {
        if (TryParse(fileName, out var key))
        {
            return key;
        }

        throw new FormatException($"'{fileName}' is not a valid Bethesda plugin file name (.esm, .esp, or .esl).");
    }

    public static bool TryParse(string? fileName, out PluginKey pluginKey)
    {
        pluginKey = Null;
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var trimmed = fileName.Trim();
        if (ContainsPathSeparator(trimmed))
        {
            return false;
        }

        var dotIndex = trimmed.LastIndexOf('.');
        if (dotIndex <= 0 || dotIndex == trimmed.Length - 1)
        {
            return false;
        }

        var stem = trimmed[..dotIndex];
        if (string.IsNullOrWhiteSpace(stem))
        {
            return false;
        }

        var ext = trimmed[dotIndex..];
        PluginType type;
        if (ext.Equals(".esm", StringComparison.OrdinalIgnoreCase))
        {
            type = PluginType.Master;
        }
        else if (ext.Equals(".esl", StringComparison.OrdinalIgnoreCase))
        {
            type = PluginType.Light;
        }
        else if (ext.Equals(".esp", StringComparison.OrdinalIgnoreCase))
        {
            type = PluginType.Plugin;
        }
        else
        {
            return false;
        }

        pluginKey = new PluginKey(stem, type);
        return true;
    }

    public bool Equals(PluginKey other)
    {
        if (IsNull && other.IsNull)
        {
            return true;
        }

        if (IsNull || other.IsNull)
        {
            return false;
        }

        return Type == other.Type
            && string.Equals(Name, other.Name, StringComparison.OrdinalIgnoreCase);
    }

    public override int GetHashCode()
    {
        if (IsNull)
        {
            return 0;
        }

        return HashCode.Combine(
            StringComparer.OrdinalIgnoreCase.GetHashCode(Name),
            Type);
    }

    public int CompareTo(PluginKey other)
    {
        if (IsNull && other.IsNull)
        {
            return 0;
        }

        if (IsNull)
        {
            return -1;
        }

        if (other.IsNull)
        {
            return 1;
        }

        var nameComparison = StringComparer.OrdinalIgnoreCase.Compare(Name, other.Name);
        return nameComparison != 0 ? nameComparison : Type.CompareTo(other.Type);
    }

    public override string ToString() => FileName;

    private static bool ContainsPathSeparator(string value)
        => value.IndexOfAny(['\\', '/', ':']) >= 0;
}
