using Hi3Helper.NeteaseGames.Core.Management;
using Hi3Helper.Plugin.Core.Management;
using Hi3Helper.Plugin.Core.Management.PresetConfig;
using Hi3Helper.Plugin.Core.UI.Settings;

namespace Hi3Helper.Plugin.SoR;

public partial class Exports
{
    protected override GameSettingsPage? GetGameSettingsPageCore(IPluginPresetConfig presetConfig)
        => NeteaseGamesGameSettingsStore.GetFor(ResolveProfileKey(presetConfig)).BuildSettingsPage();

    protected override void SetGameSettingValueCore(IPluginPresetConfig presetConfig, string key, string value)
        => NeteaseGamesGameSettingsStore.GetFor(ResolveProfileKey(presetConfig)).SetValue(key, value);

    protected override void ApplyGameSettingsCore(IPluginPresetConfig presetConfig)
        => NeteaseGamesGameSettingsStore.GetFor(ResolveProfileKey(presetConfig)).Apply();

    private static string ResolveProfileKey(IPluginPresetConfig presetConfig)
    {
        presetConfig.comGet_GameManager(out IGameManager? manager);
        return manager is NeteaseGamesGameManager netManager
            ? netManager.ProfileKey
            : NeteaseGamesGameSettingsStore.DefaultProfileKey;
    }
}
