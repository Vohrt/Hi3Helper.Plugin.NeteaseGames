using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using Hi3Helper.NeteaseGames.Core.Localization;
using Hi3Helper.Plugin.Core;
using Hi3Helper.Plugin.Core.UI.Settings;
using Microsoft.Extensions.Logging;

namespace Hi3Helper.NeteaseGames.Core.Management;

/// <summary>
///     NativeAOT-safe, 5-language localized, per-profile persistent settings store and declarative
///     <see cref="GameSettingsPage"/> provider shared by NetEase plugins.
/// </summary>
public sealed class NeteaseGamesGameSettingsStore
{
    public const string DefaultProfileKey = "SeaOfRemnants";

    public const string KeyGraphicsApi      = "launch.graphics_api";
    public const string KeyPsoPrecache      = "launch.pso_precache";
    public const string KeyUseStoredSession = "launch.use_stored_session";
    public const string KeyParallelism      = "download.parallelism";
    public const string KeyCustomBackground = "media.custom_background";

    public const string GraphicsApiDx12 = "dx12";
    public const string GraphicsApiDx11 = "dx11";

    public const int MinParallelism = 1;
    public const int MaxParallelism = 8;

    private static readonly ConcurrentDictionary<string, NeteaseGamesGameSettingsStore> Stores =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _settingsFilePath;
    private readonly object _sync = new();

    private NeteaseGamesSettingsModel _committed;
    private NeteaseGamesSettingsModel? _staged;
    private long _lastWriteUtcTicks;

    private NeteaseGamesGameSettingsStore(string settingsFilePath)
    {
        _settingsFilePath = settingsFilePath;
        _committed = LoadFromDiskUnsafe(out _lastWriteUtcTicks);
    }

    /// <summary>Gets the shared store for a plugin profile (persisted under LocalAppData).</summary>
    public static NeteaseGamesGameSettingsStore GetFor(string? profileKey = null)
    {
        string key = string.IsNullOrWhiteSpace(profileKey) ? DefaultProfileKey : profileKey.Trim();
        return Stores.GetOrAdd(key, static k =>
        {
            string baseDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "CollapseLauncher", "Plugins", "NeteaseGames", k);
            return new NeteaseGamesGameSettingsStore(Path.Combine(baseDir, "settings.json"));
        });
    }

    /// <summary>Creates an isolated store backed by an explicit file path (for deterministic tests).</summary>
    internal static NeteaseGamesGameSettingsStore CreateForPath(string settingsFilePath)
        => new(settingsFilePath);

    /// <summary>Returns an immutable snapshot of the currently committed settings.</summary>
    public NeteaseGamesSettingsSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            return _committed.ToSnapshot();
        }
    }

    /// <summary>Builds the localized Collapse <see cref="GameSettingsPage"/>.</summary>
    public GameSettingsPage BuildSettingsPage()
    {
        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            NeteaseGamesSettingsModel view = _staged ?? _committed;
            string L(string key) => NeteaseGamesLocalization.Get(key);

            var sections = new List<GameSettingsSection>(3)
            {
                new(
                    L("Settings.LaunchSection"),
                    [
                        GameSettingEntry.Choice(
                            KeyGraphicsApi,
                            L("Settings.GraphicsApiTitle"),
                            NormalizeGraphicsApi(view.GraphicsApi),
                            [
                                new GameSettingChoice(GraphicsApiDx12, L("Settings.GraphicsApiDx12")),
                                new GameSettingChoice(GraphicsApiDx11, L("Settings.GraphicsApiDx11"))
                            ],
                            L("Settings.GraphicsApiDesc")),
                        GameSettingEntry.Toggle(
                            KeyPsoPrecache,
                            L("Settings.PsoPrecacheTitle"),
                            view.PsoPrecache,
                            L("Settings.PsoPrecacheDesc")),
                        GameSettingEntry.Toggle(
                            KeyUseStoredSession,
                            L("Settings.UseStoredSessionTitle"),
                            view.UseStoredSession,
                            L("Settings.UseStoredSessionDesc"))
                    ])
                {
                    Description = L("Settings.LaunchDesc")
                },

                new(
                    L("Settings.DownloadSection"),
                    [
                        GameSettingEntry.Number(
                            KeyParallelism,
                            L("Settings.ParallelismTitle"),
                            view.DownloadParallelism,
                            MinParallelism,
                            MaxParallelism,
                            1,
                            L("Settings.ParallelismDesc"))
                    ])
                {
                    Description = L("Settings.DownloadDesc")
                },

                new(
                    L("Settings.AppearanceSection"),
                    [
                        GameSettingEntry.Text(
                            KeyCustomBackground,
                            L("Settings.CustomBackgroundTitle"),
                            view.CustomBackground,
                            L("Settings.CustomBackgroundDesc"),
                            placeholder: L("Settings.CustomBackgroundPlaceholder"))
                    ])
                {
                    Description = L("Settings.AppearanceDesc")
                }
            };

            return new GameSettingsPage(sections)
            {
                Title = L("Settings.PageTitle")
            };
        }
    }

    public void SetValue(string key, string value)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return;
        }

        lock (_sync)
        {
            ReloadIfChangedOnDiskUnsafe();
            _staged ??= _committed.Clone();

            if (key.Equals(KeyGraphicsApi, StringComparison.OrdinalIgnoreCase))
            {
                _staged.GraphicsApi = NormalizeGraphicsApi(value);
                return;
            }

            if (key.Equals(KeyPsoPrecache, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag))
                {
                    _staged.PsoPrecache = flag;
                }

                return;
            }

            if (key.Equals(KeyUseStoredSession, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseBool(value, out bool flag))
                {
                    _staged.UseStoredSession = flag;
                }

                return;
            }

            if (key.Equals(KeyParallelism, StringComparison.OrdinalIgnoreCase))
            {
                if (TryParseDouble(value, out double parsed))
                {
                    _staged.DownloadParallelism = Math.Clamp((int)Math.Round(parsed), MinParallelism, MaxParallelism);
                }

                return;
            }

            if (key.Equals(KeyCustomBackground, StringComparison.OrdinalIgnoreCase))
            {
                _staged.CustomBackground = (value ?? string.Empty).Trim();
            }
        }
    }

    public void Apply()
    {
        lock (_sync)
        {
            if (_staged is not null)
            {
                _committed = _staged.Clone();
                _staged = null;
            }

            SaveToDiskUnsafe(_committed, out _lastWriteUtcTicks);
        }
    }

    /// <summary>
    ///     Builds the unquoted game command line from the official template, applying the user's persisted
    ///     graphics API and PSO precache preferences unless overridden by explicit tokens in
    ///     <paramref name="additionalArgs"/>.
    /// </summary>
    public static string BuildLaunchArguments(string? additionalArgs, NeteaseGamesSettingsSnapshot snapshot)
    {
        string extra = string.IsNullOrWhiteSpace(additionalArgs) ? string.Empty : additionalArgs.Trim();
        string[] extraTokens = extra.Length == 0
            ? []
            : extra.Split(' ', StringSplitOptions.RemoveEmptyEntries);

        bool extraOverridesDx = false;
        bool extraOverridesPso = false;
        foreach (string token in extraTokens)
        {
            if (token.Equals("--dx11", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("--dx12", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("-dx11", StringComparison.OrdinalIgnoreCase) ||
                token.Equals("-dx12", StringComparison.OrdinalIgnoreCase))
            {
                extraOverridesDx = true;
            }
            else if (token.StartsWith("--use-pso-precache=", StringComparison.OrdinalIgnoreCase))
            {
                extraOverridesPso = true;
            }
        }

        var parts = new List<string>(5)
        {
            "--start=Python"
        };

        if (!extraOverridesPso)
        {
            parts.Add(snapshot.PsoPrecache ? "--use-pso-precache=1" : "--use-pso-precache=0");
        }

        parts.Add("--python-args=innerdesktop;script_mode#RELEASE_MODE");

        if (!extraOverridesDx)
        {
            string api = NormalizeGraphicsApi(snapshot.GraphicsApi);
            parts.Add(api == GraphicsApiDx11 ? "--dx11" : "--dx12");
        }

        if (extra.Length > 0)
        {
            parts.Add(extra);
        }

        return string.Join(' ', parts);
    }

    internal static string NormalizeGraphicsApi(string? value)
        => string.Equals(value, GraphicsApiDx11, StringComparison.OrdinalIgnoreCase)
            ? GraphicsApiDx11
            : GraphicsApiDx12;

    private void ReloadIfChangedOnDiskUnsafe()
    {
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return;
            }

            long ticks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
            if (ticks == _lastWriteUtcTicks)
            {
                return;
            }

            _committed = LoadFromDiskUnsafe(out _lastWriteUtcTicks);
        }
        catch
        {
            // Keep existing in-memory copy if file is transiently inaccessible.
        }
    }

    private NeteaseGamesSettingsModel LoadFromDiskUnsafe(out long lastWriteTicks)
    {
        lastWriteTicks = 0;
        try
        {
            if (!File.Exists(_settingsFilePath))
            {
                return NeteaseGamesSettingsModel.CreateDefault();
            }

            lastWriteTicks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
            string json = File.ReadAllText(_settingsFilePath);
            NeteaseGamesSettingsModel? parsed = JsonSerializer.Deserialize(
                json, NeteaseGamesSettingsJsonContext.Default.NeteaseGamesSettingsModel);
            if (parsed is null)
            {
                return NeteaseGamesSettingsModel.CreateDefault();
            }

            parsed.Normalize();
            return parsed;
        }
        catch (Exception ex)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGamesSettings] Failed to read settings '{Path}', using defaults: {Msg}",
                _settingsFilePath, ex.Message);
            return NeteaseGamesSettingsModel.CreateDefault();
        }
    }

    private void SaveToDiskUnsafe(NeteaseGamesSettingsModel model, out long lastWriteTicks)
    {
        lastWriteTicks = _lastWriteUtcTicks;
        string? dir = Path.GetDirectoryName(_settingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string tempPath = _settingsFilePath + ".tmp";
        string json = JsonSerializer.Serialize(
            model, NeteaseGamesSettingsJsonContext.Default.NeteaseGamesSettingsModel);

        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _settingsFilePath, overwrite: true);
        lastWriteTicks = File.GetLastWriteTimeUtc(_settingsFilePath).Ticks;
    }

    private static bool TryParseBool(string? value, out bool result)
    {
        if (bool.TryParse(value, out result))
        {
            return true;
        }

        if (value == "1")
        {
            result = true;
            return true;
        }

        if (value == "0")
        {
            result = false;
            return true;
        }

        result = false;
        return false;
    }

    private static bool TryParseDouble(string? value, out double result)
    {
        if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out result) &&
            double.IsFinite(result))
        {
            return true;
        }

        result = 0;
        return false;
    }
}

/// <summary>Immutable snapshot of persisted per-profile NetEase plugin settings.</summary>
public sealed record NeteaseGamesSettingsSnapshot(
    string GraphicsApi,
    bool PsoPrecache,
    bool UseStoredSession,
    int DownloadParallelism,
    string CustomBackground);

internal sealed class NeteaseGamesSettingsModel
{
    public string GraphicsApi { get; set; } = NeteaseGamesGameSettingsStore.GraphicsApiDx12;
    public bool PsoPrecache { get; set; } = true;
    public bool UseStoredSession { get; set; } = true;
    public int DownloadParallelism { get; set; } = NeteaseGamesDownloader.DefaultParallelism;
    public string CustomBackground { get; set; } = string.Empty;

    public static NeteaseGamesSettingsModel CreateDefault() => new();

    public void Normalize()
    {
        GraphicsApi = NeteaseGamesGameSettingsStore.NormalizeGraphicsApi(GraphicsApi);
        DownloadParallelism = Math.Clamp(
            DownloadParallelism <= 0 ? NeteaseGamesDownloader.DefaultParallelism : DownloadParallelism,
            NeteaseGamesGameSettingsStore.MinParallelism,
            NeteaseGamesGameSettingsStore.MaxParallelism);
        CustomBackground = (CustomBackground ?? string.Empty).Trim();
    }

    public NeteaseGamesSettingsModel Clone() => new()
    {
        GraphicsApi         = GraphicsApi,
        PsoPrecache         = PsoPrecache,
        UseStoredSession    = UseStoredSession,
        DownloadParallelism = DownloadParallelism,
        CustomBackground    = CustomBackground
    };

    public NeteaseGamesSettingsSnapshot ToSnapshot() => new(
        GraphicsApi,
        PsoPrecache,
        UseStoredSession,
        DownloadParallelism,
        CustomBackground);
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(NeteaseGamesSettingsModel))]
internal sealed partial class NeteaseGamesSettingsJsonContext : JsonSerializerContext;
