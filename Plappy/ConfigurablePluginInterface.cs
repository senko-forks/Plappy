using System.Reflection;
using System.Runtime.ExceptionServices;
using Dalamud.Configuration;
using Dalamud.Plugin;

namespace Plappy;

/// <summary>
/// Forwards the plugin interface to libraries (such as LinkUi) that ask it for
/// configuration paths, while keeping every configuration call on the original
/// "Plappy" files instead of the fork's separate InternalName.
/// </summary>
internal class ConfigurablePluginInterface : DispatchProxy
{
    private IDalamudPluginInterface inner = null!;
    private PluginConfigurations configs = null!;
    private string configName = string.Empty;

    public static IDalamudPluginInterface Wrap(IDalamudPluginInterface inner, string configRoot, string configName)
    {
        var proxy = Create<IDalamudPluginInterface, ConfigurablePluginInterface>();
        var self = (ConfigurablePluginInterface)(object)proxy;
        self.inner = inner;
        self.configs = new PluginConfigurations(configRoot);
        self.configName = configName;
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod == null)
            return null;
        switch (targetMethod.Name)
        {
            case "GetPluginConfigDirectory":
                return configs.GetDirectory(configName);
            case "get_ConfigDirectory":
                return configs.GetConfigDirectory(configName);
            case "get_ConfigFile":
                return configs.GetConfigFile(configName);
            case "GetPluginConfig":
                return configs.LoadForType<Configuration>(configName);
            case "SavePluginConfig":
                configs.Save((IPluginConfiguration)args![0]!, configName, inner.WorkingPluginId);
                return null;
            default:
                try
                {
                    return targetMethod.Invoke(inner, args);
                }
                catch (TargetInvocationException e) when (e.InnerException != null)
                {
                    ExceptionDispatchInfo.Capture(e.InnerException).Throw();
                    throw;
                }
        }
    }
}
