using AutoQACNative.Core.Domain;
using Mutagen.Bethesda.Plugins;

namespace AutoQACNative.Core.Adapters;

/// <summary>
/// Conversion helpers bridging AutoQACNative's lightweight domain identities and Mutagen's
/// ModKey/FormKey types strictly inside the Adapters boundary.
/// </summary>
public static class MutagenKeyConversions
{
    public static ModKey ToModKey(this PluginKey pluginKey)
    {
        if (pluginKey.IsNull)
        {
            return ModKey.Null;
        }

        var modType = pluginKey.Type switch
        {
            PluginType.Master => ModType.Master,
            PluginType.Light => ModType.Light,
            PluginType.Plugin => ModType.Plugin,
            _ => throw new ArgumentOutOfRangeException(nameof(pluginKey), pluginKey.Type, "Unsupported plugin type.")
        };

        return new ModKey(pluginKey.Name, modType);
    }

    public static PluginKey ToPluginKey(this ModKey modKey)
    {
        if (modKey.IsNull)
        {
            return PluginKey.Null;
        }

        var pluginType = modKey.Type switch
        {
            ModType.Master => PluginType.Master,
            ModType.Light => PluginType.Light,
            ModType.Plugin => PluginType.Plugin,
            _ => throw new ArgumentOutOfRangeException(nameof(modKey), modKey.Type, "Unsupported Mutagen ModType.")
        };

        return new PluginKey(modKey.Name, pluginType);
    }

    public static FormKey ToFormKey(this RecordIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        return new FormKey(identity.OriginatingPlugin.ToModKey(), identity.FormId);
    }

    public static RecordIdentity ToRecordIdentity(
        this FormKey formKey,
        string signature,
        string? editorId = null)
        => new(formKey.ModKey.ToPluginKey(), formKey.ID, signature, editorId);
}
