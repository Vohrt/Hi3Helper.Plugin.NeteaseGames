using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using Hi3Helper.Plugin.Core;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace Hi3Helper.NeteaseGames.Core;

/// <summary>
///     The on-disk layout of a NetEase game installation (Messiah engine, no official launcher required).
/// </summary>
public static class NeteaseGamesPaths
{
    /// <summary>
    ///     Relative path of the game executable.
    /// </summary>
    public const string GameExecutableRelativePath = @"Engine\Binaries\Win64Release\ywzh.exe";

    /// <summary>
    ///     Relative path of the engine version marker.
    /// </summary>
    public const string BuiltVersionRelativePath = @"Engine\Config\Built.version";

    /// <summary>
    ///     Relative path of the engine file hash list.
    /// </summary>
    public const string EngineMd5RelativePath = @"Engine\md5_engine.txt";

    /// <summary>
    ///     Relative path of the patch working directory.
    /// </summary>
    public const string PatchDirectoryRelativePath = @"LocalData\Patch";

    /// <summary>
    ///     The name of the staged game executable the launcher downloads next to the running one.
    ///     <para>
    ///         The game executable hands the start over to <c>ywzh_.exe</c> (the freshly downloaded build) and
    ///         exits; the staged build is the one that keeps running. Both names have to be followed when the
    ///         lifetime of the game is tracked.
    ///     </para>
    /// </summary>
    public const string StagedGameExecutableName = "ywzh_.exe";

    /// <summary>
    ///     Relative path of the user documents (version data, notices, hotfix cache).
    /// </summary>
    public const string DocumentsRelativePath = "Documents";

    /// <summary>
    ///     Name of the local patch list file.
    /// </summary>
    public const string PatchListFileName = "patchlist_windows64_normal.txt";

    /// <summary>
    ///     Name of the local patch md5 file.
    /// </summary>
    public const string PatchMd5FileName = "patchmd5_windows64_normal.txt";

    /// <summary>
    ///     Name of the local package version file.
    /// </summary>
    public const string PackageVersionFileName = "pkgversion";

    /// <summary>
    ///     Name of the local game version token file.
    /// </summary>
    public const string GameVersionFileName = "gameversion";

    /// <summary>
    ///     Name of the local latest engine version file.
    /// </summary>
    public const string LatestEngineVersionFileName = "latest_engine_ver";

    /// <summary>
    ///     Name of the local package check file.
    /// </summary>
    public const string PackageCheckFileName = "pkgcheck";

    /// <summary>
    ///     Name of the local patch state JSON file (HEX_ encoded).
    /// </summary>
    public const string PatchInfoFileName = "patch_info";

    /// <summary>
    ///     Name of the fenbao mode marker file (<c>0</c> once fresh install finishes).
    /// </summary>
    public const string FenbaoModeFileName = "fenbao_mode";

    /// <summary>
    ///     Name of the graphics API mode file (<c>dx12</c>).
    /// </summary>
    public const string DxModeFileName = "dxmode";

    /// <summary>
    ///     Name of the active shader driver file (<c>dx12</c>).
    /// </summary>
    public const string CurDriverFileName = "cur_driver";

    /// <summary>
    ///     Name of the JSON file mirroring <c>package_version</c> and <c>patch_version</c>.
    /// </summary>
    public const string VersionDataFileName = "versiondata.json";

    /// <summary>
    ///     Relative path of the engine dump config carrying <c>Conditions.package_version</c>.
    /// </summary>
    public const string DumpConfigRelativePath = @"Engine\Binaries\Win64Release\dump.config";

    /// <summary>
    ///     Name of the root v4 binary archive index whose shards carry <c>pkgversion</c>.
    /// </summary>
    public const string ResourcesMpkInfoFileName = "Resources.mpkinfo";

    /// <summary>
    ///     File prefix of the root <c>Resources*.mpk</c> shard family.
    /// </summary>
    public const string ResourcesMpkPrefix = "Resources";

    /// <summary>
    ///     Name of the compiled binary v4 shader index in <c>LocalData\Patch</c>.
    /// </summary>
    public const string ShaderBinaryIndexFileName = "ResourceExA.mpkinfo";

    /// <summary>
    ///     The key the official launcher owns, relative to <c>HKEY_CURRENT_USER</c>.
    ///     <para>
    ///         The launcher stores only values in it (<c>InstPath</c>, <c>AdditionalPaths</c>,
    ///         <c>APP_EXE_NAME</c>) and creates no sub keys, so it can safely act as the parent of the key the
    ///         host uses for the Collapse specific settings of this game.
    ///     </para>
    /// </summary>
    public const string LauncherRegistryKeyName = "OB_ywzh_launcher_PC";

    /// <summary>
    ///     The full path of the launcher key below <c>HKEY_CURRENT_USER</c> (used for the installation
    ///     discovery, which reads the key directly).
    /// </summary>
    public const string RegistryKeyPath = @"Software\" + LauncherRegistryKeyName;

    /// <summary>
    ///     The <c>GameVendorName</c> of the preset.
    ///     <para>
    ///         The host composes the settings key as <c>Software\{vendor}\{game}</c>. Naming the vendor after the
    ///         launcher key puts the Collapse settings <b>below the official key</b>
    ///         (<c>Software\OB_ywzh_launcher_PC\Collapse</c>) instead of next to it - the launcher keeps its own
    ///         values in the parent key untouched, and it is obvious who owns the child key.
    ///     </para>
    /// </summary>
    public const string CollapseSettingsVendorName = LauncherRegistryKeyName;

    /// <summary>
    ///     The <c>GameRegistryKeyName</c> of the preset (the leaf key that holds the Collapse settings).
    /// </summary>
    public const string CollapseSettingsKeyName = "Collapse";

    /// <summary>
    ///     The registry value that holds the game directories.
    /// </summary>
    public const string RegistryAdditionalPathsValue = "AdditionalPaths";

    /// <summary>
    ///     The registry value that holds the launcher directory.
    /// </summary>
    public const string RegistryInstallPathValue = "InstPath";

    /// <summary>
    ///     The registry value that holds the game executable name.
    /// </summary>
    public const string RegistryExecutableValue = "APP_EXE_NAME";
}

/// <summary>
///     The versions that are currently installed, read purely from local files.
/// </summary>
public sealed class NeteaseGamesLocalState
{
    private static readonly ConcurrentDictionary<string, (DateTime WriteTime, long Length, NeteaseGamesPatchList? List)>
        PatchListCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    ///     The content/package version (<c>pkgversion</c>), e.g. <c>6521279</c>.
    /// </summary>
    public long PackageVersion { get; init; }

    /// <summary>
    ///     The patch version announced by the local <c>patchmd5</c> file, e.g. <c>6534552</c>.
    /// </summary>
    public long PatchVersion { get; init; }

    /// <summary>
    ///     The engine version string, e.g. <c>261014173721_4a476f25b_release_r0000_6ad03d31</c>.
    /// </summary>
    public string EngineVersion { get; init; } = string.Empty;

    /// <summary>
    ///     The latest engine version timestamp, e.g. <c>202610151759</c>.
    /// </summary>
    public string LatestEngineVersion { get; init; } = string.Empty;

    /// <summary>
    ///     The raw game version token, e.g. <c>CN_windows_0a66d2e2a_6521279_6534552</c>.
    /// </summary>
    public string GameVersionToken { get; init; } = string.Empty;

    /// <summary>
    ///     The shader cache version.
    /// </summary>
    public string ShaderVersion { get; init; } = string.Empty;

    /// <summary>
    ///     The content version the installation was last brought to, read from the first line of the local
    ///     <c>patchmd5</c> record.
    ///     <para>
    ///         The official launcher stores the remote manifest verbatim, so this is the content directory the
    ///         files on disk came from. It is compared with the remote one to decide whether side files such as
    ///         <c>shadercachelist_dx12.txt</c> have to be re-fetched.
    ///     </para>
    /// </summary>
    public string ContentVersion { get; init; } = string.Empty;

    /// <summary>
    ///     The fingerprint of the base shard tier the installation was brought to, read from
    ///     <c>@metadata@.@bigpatchmd5@</c> of the local <c>patchmd5</c> record.
    ///     <para>
    ///         The remote manifest announces the same field for the current round. Comparing the two is how a
    ///         round is judged to be a pure delta even when <c>@bigpatchopen@</c> is on (which it always is on the
    ///         live branch) - see <c>NeteaseGamesGameInstaller.VerifyBaseTierCompletable</c>.
    ///     </para>
    /// </summary>
    public string BigPatchMd5 { get; init; } = string.Empty;

    /// <summary>
    ///     <c>@metadata@.@shadercachelistmd5@["shadercachelist_dx12.txt"]</c> of the installed round - the hash of
    ///     the shader cache list that was written to disk.
    ///     <para>
    ///         The remote manifest announces the same field for the round being offered; comparing the two is the
    ///         authoritative "does shadercachelist_dx12.txt need a refresh" test. Using the content version instead
    ///         planned a 7,985,520 byte re-download on every round even when the file had not changed.
    ///     </para>
    /// </summary>
    public string ShaderCacheListMd5 { get; init; } = string.Empty;

    /// <summary>
    ///     Reads the local state from a game installation directory.
    ///     <para>
    ///         <b>Version sources, in the order the official launcher uses them.</b>
    ///     </para>
    ///     <para>
    ///         The official launcher keeps its record in <c>patchmd5_windows64_normal.txt</c>: the file is a
    ///         verbatim copy of the remote <c>OB_patchmd5_*.txt</c> whose fourth line is the installed
    ///         <c>@private_res_version@</c>. Everything else in the installation (<c>gameversion</c>,
    ///         <c>Documents\versiondata.json</c>) is written by the <i>game client</i>, so it only advances when
    ///         the client itself ran - never when a launcher installed an update.
    ///     </para>
    ///     <para>
    ///         This is why the version is read from the sources the launcher maintains first and the client's
    ///         files last: reading a client file after a plugin update reported the previous version, so the
    ///         host kept offering the update it had just installed.
    ///     </para>
    /// </summary>
    /// <param name="gameDirectory">The root of the game installation.</param>
    public static NeteaseGamesLocalState Read(string gameDirectory)
    {
        string patchDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.PatchDirectoryRelativePath);
        string documentsDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.DocumentsRelativePath);

        long packageVersion = ReadInt(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageVersionFileName));

        // Two different versions live side by side and they are NOT interchangeable:
        //
        //   pkgversion         6521279   the base package / client version (4th field of `gameversion`)
        //   patchmd5 line 4    6582435   the patch version (5th field of `gameversion`)
        //
        // The official launcher decides whether an update is needed by comparing the patch version against
        // @private_res_version@, so `patchmd5` is the primary source here. `pkgversion` is only a fallback for
        // installations that never ran the launcher, and it must not be preferred: after a launcher run it holds
        // 6521279 while the patch version is 6582435, which made the plugin report a permanent update.
        long patchVersion = 0;
        string engineVersion = ReadText(Path.Combine(gameDirectory, NeteaseGamesPaths.BuiltVersionRelativePath));
        string latestEngineVersion = ReadText(Path.Combine(patchDirectory, NeteaseGamesPaths.LatestEngineVersionFileName));
        string gameVersionToken = ReadText(Path.Combine(patchDirectory, NeteaseGamesPaths.GameVersionFileName));
        string shaderVersion = string.Empty;
        string contentVersion = string.Empty;
        string bigPatchMd5 = string.Empty;
        string shaderCacheListMd5 = string.Empty;

        // The launcher's own record: a verbatim copy of the remote patchmd5, whose fourth line is the installed
        // @private_res_version@ and whose @metadata@ block repeats it.
        string patchMd5File = Path.Combine(patchDirectory, NeteaseGamesPaths.PatchMd5FileName);
        if (File.Exists(patchMd5File))
        {
            try
            {
                byte[] raw = File.ReadAllBytes(patchMd5File);

                // The launcher stores the file inside the HEX_ envelope; a copy taken straight from the content
                // host is plain text. Both shapes occur on disk.
                byte[] plain = NeteaseGamesCrypto.IsHexEnvelope(raw)
                    ? NeteaseGamesCrypto.DecryptHexEnvelope(raw)
                    : raw;

                string text = System.Text.Encoding.UTF8.GetString(plain);
                long recorded = ReadPatchMd5Version(text);
                if (recorded > 0)
                {
                    patchVersion = recorded;
                }

                // Line 0 of the same record is the content version the installation was brought to; it decides
                // whether side files of that round are already on disk.
                contentVersion = ReadPatchMd5ContentVersion(text);

                // The same record carries the fingerprint of the base tier that round installed. It is the only
                // way to tell "big patch round with an unchanged base tier" from "the base tier really moved".
                bigPatchMd5 = ReadPatchMd5BaseFingerprint(text);

                // Same record, same metadata block: the hash of the shader cache list this round installed.
                shaderCacheListMd5 = ReadPatchMd5ShaderCacheListHash(text);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException)
            {
                // A broken patchmd5 file must not prevent the rest of the state from being read.
            }
        }

        // `pkgversion` is the base package version, not the patch version, so it is only a last resort for the
        // patch version (an installation that has neither a patchmd5 nor versiondata).
        if (patchVersion <= 0 && packageVersion > 0)
        {
            patchVersion = packageVersion;
        }

        // versiondata.json is written by the game client, not by the plugin, so it goes stale as soon as an
        // update is installed without the client running. It only fills in what has no other source (the engine
        // and shader versions) and the version counters as a last resort.
        string versionDataFile = Path.Combine(documentsDirectory, "versiondata.json");
        if (File.Exists(versionDataFile))
        {
            try
            {
                using JsonDocument document = JsonDocument.Parse(File.ReadAllBytes(versionDataFile));
                JsonElement root = document.RootElement;
                if (packageVersion <= 0 &&
                    root.TryGetProperty("package_version", out JsonElement packageValue) &&
                    TryGetInt64Flexible(packageValue, out long parsedPackage))
                {
                    packageVersion = parsedPackage;
                }

                if (patchVersion <= 0 &&
                    root.TryGetProperty("patch_version", out JsonElement patchValue) &&
                    TryGetInt64Flexible(patchValue, out long parsedPatch))
                {
                    patchVersion = parsedPatch;
                }

                // ⚠ Do NOT overwrite the engine version with this value when the installation has its own
                // `Engine\Config\Built.version`. The two are written by different components and have different
                // shapes: `Built.version` is the launcher's "(timestamp)_(hash)_release" while versiondata.json
                // carries the client's "_r0000_(hash)" suffix. Mixing them made HasEngineUpdate report an update
                // on every start (measured 2026-10-24) and re-planned 277 engine files / 1.14 GB each round.
                if (string.IsNullOrEmpty(engineVersion) &&
                    root.TryGetProperty("engine_version", out JsonElement engineValue) &&
                    engineValue.ValueKind == JsonValueKind.String)
                {
                    engineVersion = engineValue.GetString() ?? engineVersion;
                }

                if (root.TryGetProperty("shader_version", out JsonElement shaderValue) &&
                    shaderValue.ValueKind == JsonValueKind.String)
                {
                    shaderVersion = shaderValue.GetString() ?? string.Empty;
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                // Ignore malformed version data.
            }
        }

        return new NeteaseGamesLocalState
        {
            PackageVersion = packageVersion,
            PatchVersion = patchVersion,
            EngineVersion = engineVersion,
            LatestEngineVersion = latestEngineVersion,
            GameVersionToken = gameVersionToken,
            ShaderVersion = shaderVersion,
            ContentVersion = contentVersion,
            BigPatchMd5 = bigPatchMd5,
            ShaderCacheListMd5 = shaderCacheListMd5
        };
    }

    /// <summary>
    ///     Reads the content version from the first line of a decrypted <c>patchmd5</c> record.
    ///     <para>
    ///         The line is the directory the launcher downloaded that round's objects from (17 digits on the live
    ///         branch). Anything that is not a plain numeric stamp is rejected, so a malformed record cannot be
    ///         mistaken for a version.
    ///     </para>
    /// </summary>
    /// <param name="text">The decrypted text of a patchmd5 file.</param>
    /// <returns>The content version, or an empty string when it cannot be read.</returns>
    public static string ReadPatchMd5ContentVersion(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        int bodyStart = text.IndexOf('{');
        string header = bodyStart >= 0 ? text[..bodyStart] : text;
        string[] lines = header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return string.Empty;
        }

        string candidate = lines[0].Trim('"');
        return NeteaseGamesPatchManifest.IsContentVersion(candidate) ? candidate : string.Empty;
    }

    /// <summary>
    ///     Reads <c>@metadata@.@bigpatchmd5@</c> - the fingerprint of the base shard tier - from a decrypted
    ///     <c>patchmd5</c> record.
    ///     <para>
    ///         This is the value the round installed to disk was built against. Comparing it with the remote one is
    ///         what tells a "big patch round that only touched the delta tier" apart from a round that really
    ///         rewrites <c>Patch.mpk</c> / <c>Patch1..127</c>.
    ///     </para>
    /// </summary>
    /// <param name="text">The decrypted text of a patchmd5 file.</param>
    /// <returns>The fingerprint as stored (a decimal token), or an empty string when absent.</returns>
    public static string ReadPatchMd5BaseFingerprint(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        int index = text.IndexOf("\"@bigpatchmd5@\"", StringComparison.Ordinal);
        if (index < 0)
        {
            return string.Empty;
        }

        int colon = text.IndexOf(':', index);
        if (colon < 0)
        {
            return string.Empty;
        }

        int start = colon + 1;
        while (start < text.Length && char.IsWhiteSpace(text[start]))
        {
            start++;
        }

        bool quoted = start < text.Length && text[start] == '"';
        if (quoted)
        {
            start++;
        }

        int end = start;
        while (end < text.Length && (char.IsAsciiDigit(text[end]) || text[end] == '-'))
        {
            end++;
        }

        return end > start ? text[start..end] : string.Empty;
    }

    /// <summary>
    ///     Reads <c>@metadata@.@shadercachelistmd5@["shadercachelist_dx12.txt"]</c> from a decrypted
    ///     <c>patchmd5</c> record.
    /// </summary>
    /// <param name="text">The decrypted text of a patchmd5 file.</param>
    /// <returns>The hash as stored (a decimal token), or an empty string when absent.</returns>
    public static string ReadPatchMd5ShaderCacheListHash(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        int index = text.IndexOf("\"@shadercachelistmd5@\"", StringComparison.Ordinal);
        if (index < 0)
        {
            return string.Empty;
        }

        int key = text.IndexOf("\"shadercachelist_dx12.txt\"", index, StringComparison.Ordinal);
        if (key < 0)
        {
            return string.Empty;
        }

        int colon = text.IndexOf(':', key);
        if (colon < 0)
        {
            return string.Empty;
        }

        int start = colon + 1;
        while (start < text.Length && (char.IsWhiteSpace(text[start]) || text[start] == '"'))
        {
            start++;
        }

        int end = start;
        while (end < text.Length && char.IsAsciiDigit(text[end]))
        {
            end++;
        }

        return end > start ? text[start..end] : string.Empty;
    }

    /// <summary>
    ///     Reads the decrypted local patch list.
    ///     <para>
    ///         The list is 17 MB of JSON with more than 230k entries, and the host asks for it from the
    ///         synchronously answered size getters, so the parsed result is cached until the file changes.
    ///     </para>
    /// </summary>
    /// <param name="gameDirectory">The root of the game installation.</param>
    public static NeteaseGamesPatchList? ReadPatchList(string gameDirectory)
    {
        string file = Path.Combine(gameDirectory, NeteaseGamesPaths.PatchDirectoryRelativePath, NeteaseGamesPaths.PatchListFileName);
        if (!File.Exists(file))
        {
            InvalidatePatchListCache(gameDirectory);
            return null;
        }

        DateTime writeTime;
        long length;
        try
        {
            FileInfo info = new(file);
            writeTime = info.LastWriteTimeUtc;
            length = info.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (PatchListCache.TryGetValue(file, out (DateTime WriteTime, long Length, NeteaseGamesPatchList? List) cached) &&
            cached.WriteTime == writeTime &&
            cached.Length == length)
        {
            return cached.List;
        }

        NeteaseGamesPatchList? list = null;
        try
        {
            byte[] raw = File.ReadAllBytes(file);

            // The list is stored in the HEX_ envelope by the game, but the content host serves it as plain text
            // and the official launcher keeps whatever it downloaded. Both shapes have to be accepted, otherwise
            // a list that came from the content host looks like a missing one and every package counts as
            // changed.
            byte[] plain = NeteaseGamesCrypto.IsHexEnvelope(raw)
                ? NeteaseGamesCrypto.DecryptHexEnvelope(raw)
                : raw;

            list = NeteaseGamesPatchList.Parse(plain);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or JsonException)
        {
            // A broken list behaves like a missing one: everything is treated as changed.
        }

        PatchListCache[file] = (writeTime, length, list);
        return list;
    }

    /// <summary>
    ///     Drops the cached patch list of an installation (call it after the installation changed).
    /// </summary>
    /// <param name="gameDirectory">The root of the game installation.</param>
    public static void InvalidatePatchListCache(string gameDirectory)
    {
        string file = Path.Combine(gameDirectory, NeteaseGamesPaths.PatchDirectoryRelativePath, NeteaseGamesPaths.PatchListFileName);
        PatchListCache.TryRemove(file, out _);
    }

    /// <summary>
    ///     Finds an existing installation by looking at the launcher registry key.
    ///     <para>
    ///         The official launcher stores the game directory in <c>AdditionalPaths</c> and its own directory
    ///         in <c>InstPath</c> - and the latter contains zero width spaces, so it must never be used as a
    ///         path directly.
    ///     </para>
    /// </summary>
    /// <returns>The game directory, or <c>null</c> when nothing was found.</returns>
    public static string? FindExistingInstallPath()
    {
        foreach (RegistryKey hive in new[] { Registry.CurrentUser, Registry.LocalMachine })
        {
            try
            {
                using RegistryKey? key = hive.OpenSubKey(NeteaseGamesPaths.RegistryKeyPath);
                if (key is null)
                {
                    continue;
                }

                string? additional = key.GetValue(NeteaseGamesPaths.RegistryAdditionalPathsValue) as string;
                if (!string.IsNullOrWhiteSpace(additional))
                {
                    foreach (string candidate in additional.Split([';', ','], StringSplitOptions.RemoveEmptyEntries))
                    {
                        string cleaned = CleanPath(candidate);
                        if (IsGameDirectory(cleaned))
                        {
                            return cleaned;
                        }
                    }
                }

                string? installPath = key.GetValue(NeteaseGamesPaths.RegistryInstallPathValue) as string;
                if (!string.IsNullOrWhiteSpace(installPath))
                {
                    string cleaned = CleanPath(installPath);
                    // The launcher lives in a sibling directory of the game directory.
                    string? parent = Path.GetDirectoryName(cleaned.TrimEnd(Path.DirectorySeparatorChar));
                    if (parent is not null && Directory.Exists(parent))
                    {
                        foreach (string candidate in Directory.EnumerateDirectories(parent))
                        {
                            if (IsGameDirectory(candidate))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException
                                           or IOException)
            {
                // Registry access may be denied; keep probing the other hive.
            }
        }

        return null;
    }

    /// <summary>
    ///     Removes the zero width characters the official launcher injects into its registry paths.
    /// </summary>
    public static string CleanPath(string path)
        => path.Replace("\u200B", string.Empty, StringComparison.Ordinal)
               .Replace("\u200C", string.Empty, StringComparison.Ordinal)
               .Replace("\u200D", string.Empty, StringComparison.Ordinal)
               .Replace("\uFEFF", string.Empty, StringComparison.Ordinal)
               .Trim();

    /// <summary>
    ///     Checks whether the given directory looks like a NetEase game installation.
    /// </summary>
    public static bool IsGameDirectory(string? directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return false;
        }

        try
        {
            return File.Exists(Path.Combine(directory, NeteaseGamesPaths.GameExecutableRelativePath));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or System.Security.SecurityException)
        {
            return false;
        }
    }

    private static bool TryGetInt64Flexible(JsonElement element, out long value)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return element.TryGetInt64(out value);
        }

        if (element.ValueKind == JsonValueKind.String)
        {
            return long.TryParse(element.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
        }

        value = 0;
        return false;
    }

    /// <summary>
    ///     Reads the installed version from the decrypted text of a <c>patchmd5</c> file.
    ///     <para>
    ///         The file is a verbatim copy of the remote <c>OB_patchmd5_*.txt</c>, whose layout is four lines
    ///         followed by the JSON body:
    ///     </para>
    ///     <code>
    ///         20261022122731826          <- sync timestamp (17 digits)
    ///         16867045629764259494       <- patch list hash
    ///         0
    ///         6582435                    <- @private_res_version@ = the installed version
    ///         { "normal": { ... }, "@metadata@": { ... } }
    ///     </code>
    ///     <para>
    ///         The fourth line is what the official launcher compares against the remote manifest, so it is read
    ///         first; the <c>@private_res_version@</c> of the embedded metadata block is used as a fallback for
    ///         files that were written without the line prefix.
    ///     </para>
    /// </summary>
    /// <param name="text">The decrypted text of a patchmd5 file.</param>
    /// <returns>The installed version, or 0 when it cannot be read.</returns>
    public static long ReadPatchMd5Version(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return 0;
        }

        // The four header lines come before the JSON body.
        int bodyStart = text.IndexOf('{');
        string header = bodyStart >= 0 ? text[..bodyStart] : text;

        string[] lines = header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length >= 4 &&
            long.TryParse(lines[3].Trim('"'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long version) &&
            version > 0)
        {
            return version;
        }

        // Fallback: the metadata block repeats the same value.
        if (bodyStart >= 0)
        {
            int index = text.IndexOf("\"@private_res_version@\"", bodyStart, StringComparison.Ordinal);
            if (index >= 0)
            {
                int colon = text.IndexOf(':', index);
                int end = text.IndexOfAny([',', '}', '\n'], colon + 1);
                if (colon > 0 && end > colon)
                {
                    string value = text[(colon + 1)..end].Trim().Trim('"');
                    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed) &&
                        parsed > 0)
                    {
                        return parsed;
                    }
                }
            }
        }

        return 0;
    }

    /// <summary>
    ///     Writes the launcher's own version record after a successful update.
    ///     <para>
    ///         The official launcher stores <c>patchmd5_windows64_normal.txt</c> as a verbatim copy of the remote
    ///         <c>OB_patchmd5_*.txt</c>: four header lines (sync timestamp, patch list hash, <c>0</c>, installed
    ///         version) followed by the JSON body. Its fourth line is what the launcher compares against the
    ///         remote manifest, so a launcher that finds the previous value there believes the update never
    ///         happened - which is exactly the state a plugin update used to leave behind.
    ///     </para>
    ///     <para>
    ///         The record is only written when the caller supplies the manifest that was installed; without it
    ///         the file is left untouched rather than being replaced with a fabricated one.
    ///     </para>
    /// </summary>
    /// <param name="patchDirectory">The <c>LocalData\Patch</c> directory of the installation.</param>
    /// <param name="version">The version that was installed.</param>
    /// <param name="manifest">The remote manifest the installation was brought to (may be null).</param>
    /// <param name="gameDirectory">The root of the installation (used for the client's own files).</param>
    /// <summary>
    ///     Writes the version records that a fresh installation needs, as soon as the tiers are on disk.
    ///     <para>
    ///         <b>Why this runs before the delta tier.</b> The records used to be written only after every object of
    ///         the whole plan had succeeded. When a 60 GB base tier and the shader tier were already assembled and a
    ///         single 7.9 MB side file then failed, the run aborted with <i>no</i> record at all - and the game, on
    ///         its next start, found no <c>patchmd5</c>, decided the base tier was missing and began re-downloading
    ///         60 GB (measured 2026-10-26). The tiers are the expensive part and they are complete at this point, so
    ///         recording them is the honest thing to do; the delta tier advances the patch counter afterwards.
    ///     </para>
    ///     <para>
    ///         <b><c>pkgversion</c>.</b> It is written only when the caller supplies a real value. The base package
    ///         version is not announced by any manifest the plugin can read (probed 2026-10-26: the content host
    ///         directories and every plausible <c>pl/*</c> name answer 404, the mini pack's
    ///         <c>latest_pkgversion</c> is a different counter), so inventing one would corrupt the vendor's
    ///         bookkeeping exactly as the earlier "write the patch version into pkgversion" bug did. An existing
    ///         file is never overwritten with a placeholder.
    ///     </para>
    /// </summary>
    /// <param name="patchDirectory">The <c>LocalData\Patch</c> directory.</param>
    /// <param name="patchVersion">The patch version the tiers were installed from (line 3 of the manifest).</param>
    /// <param name="manifest">The remote manifest (decrypted text) the record is rebuilt from.</param>
    /// <param name="gameDirectory">The root of the installation.</param>
    /// <param name="packageVersion">The base package version, or 0 when it is not known.</param>
    public static void WriteInstallVersionRecords(string patchDirectory, long patchVersion, string? manifest,
        string gameDirectory, long packageVersion)
    {
        if (patchVersion <= 0)
        {
            return;
        }

        WriteLauncherRecord(patchDirectory, patchVersion, manifest, gameDirectory);
        WritePackageVersionIfKnown(patchDirectory, packageVersion);
    }

    /// <summary>
    ///     Reads the base package version (<c>pkgversion</c>) directly from the engine payload already installed in
    ///     <paramref name="gameDirectory" />.
    ///     <para>
    ///         Checks <c>Resources.mpkinfo</c> + <c>Resources*.mpk</c> entry <c>"pkgversion"</c> first (identical to
    ///         official <c>get_pkgversion_in_package</c>), then falls back to
    ///         <c>Engine\Binaries\Win64Release\dump.config</c>'s <c>Conditions.package_version</c>. Verified across
    ///         both Nov-28 (<c>6743677</c>) and S2 (<c>6894654</c>) rounds.
    ///     </para>
    /// </summary>
    public static long ReadPackageVersionFromEnginePayload(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);

        string resourcesIndexPath = Path.Combine(gameDirectory, NeteaseGamesPaths.ResourcesMpkInfoFileName);
        if (NeteaseGamesBinaryMpkInfo.TryReadFileFromArchive(
                resourcesIndexPath,
                gameDirectory,
                NeteaseGamesPaths.ResourcesMpkPrefix,
                NeteaseGamesPaths.PackageVersionFileName,
                out byte[] rawPkgVersion))
        {
            string text = System.Text.Encoding.UTF8.GetString(rawPkgVersion).Trim();
            if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long fromArchive) &&
                fromArchive > 0)
            {
                return fromArchive;
            }
        }

        return ReadPackageVersionFromDumpConfig(Path.Combine(gameDirectory, NeteaseGamesPaths.DumpConfigRelativePath));
    }

    /// <summary>
    ///     Parses <c>Conditions.package_version</c> from <c>Engine\Binaries\Win64Release\dump.config</c>.
    /// </summary>
    public static long ReadPackageVersionFromDumpConfig(string dumpConfigPath)
    {
        if (string.IsNullOrEmpty(dumpConfigPath) || !File.Exists(dumpConfigPath))
        {
            return 0;
        }

        try
        {
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(dumpConfigPath));
            if (doc.RootElement.TryGetProperty("Conditions", out JsonElement conditions) &&
                conditions.ValueKind == JsonValueKind.Object &&
                conditions.TryGetProperty("package_version", out JsonElement pkgVer))
            {
                if (pkgVer.ValueKind == JsonValueKind.Number && pkgVer.TryGetInt64(out long num) && num > 0)
                {
                    return num;
                }

                if (pkgVer.ValueKind == JsonValueKind.String &&
                    long.TryParse(pkgVer.GetString()?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture,
                        out long parsed) && parsed > 0)
                {
                    return parsed;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Best effort fallback.
        }

        return 0;
    }

    /// <summary>
    ///     Reads <c>pkgcheck</c> (the 64-bit hash of <c>package_resource.info</c>) from
    ///     <c>Engine\md5_engine.txt</c>. Verified against official fresh and updated installs (<c>2462448220628315564</c>
    ///     on Nov-28, <c>2109467858989182231</c> on S2).
    /// </summary>
    public static string ReadPackageCheckFromEngineList(string gameDirectory)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);
        string path = Path.Combine(gameDirectory, NeteaseGamesPaths.EngineMd5RelativePath);
        if (!File.Exists(path))
        {
            return string.Empty;
        }

        try
        {
            return ExtractPackageCheckFromEngineFiles(
                NeteaseGamesEnginePatcher.ParseEngineFileList(File.ReadAllText(path)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    /// <summary>
    ///     Extracts the <c>pkgcheck</c> token from a parsed <c>md5_engine.txt</c> entry list.
    /// </summary>
    public static string ExtractPackageCheckFromEngineFiles(IEnumerable<NeteaseGamesEngineFile> engineFiles)
    {
        ArgumentNullException.ThrowIfNull(engineFiles);

        foreach (NeteaseGamesEngineFile file in engineFiles)
        {
            string target = NeteaseGamesEnginePatcher.ResolveTargetPath(file);
            if (string.Equals(target, "package_resource.info", StringComparison.OrdinalIgnoreCase) && file.Hash != 0)
            {
                return file.Hash.ToString(CultureInfo.InvariantCulture);
            }
        }

        return string.Empty;
    }

    /// <summary>
    ///     Formats the <c>gameversion</c> token (<c>CN_windows_&lt;hash&gt;_&lt;packageVersion&gt;_&lt;patchVersion&gt;</c>).
    /// </summary>
    public static string BuildGameVersionToken(string? engineVersion, long packageVersion, long patchVersion)
    {
        string shortHash = "000000000";
        if (!string.IsNullOrWhiteSpace(engineVersion))
        {
            string[] parts = engineVersion.Trim().Split('_', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].Length >= 6)
            {
                shortHash = parts[1];
            }
        }

        return string.Create(CultureInfo.InvariantCulture,
            $"CN_windows_{shortHash}_{packageVersion}_{patchVersion}");
    }

    /// <summary>
    ///     Writes the complete set of vendor fresh-install bookkeeping files after all payload tiers have been
    ///     installed and verified.
    /// </summary>
    public static void WriteFreshInstallBookkeeping(
        string gameDirectory,
        long patchVersion,
        string? manifest,
        string? latestEngineVersion,
        string? engineVersion,
        long packageVersionOverride = 0,
        string? packageCheckOverride = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);

        string patchDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.PatchDirectoryRelativePath);
        string documentsDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.DocumentsRelativePath);
        Directory.CreateDirectory(patchDirectory);
        Directory.CreateDirectory(documentsDirectory);

        long packageVersion = packageVersionOverride > 0
            ? packageVersionOverride
            : ReadPackageVersionFromEnginePayload(gameDirectory);
        string packageCheck = !string.IsNullOrWhiteSpace(packageCheckOverride)
            ? packageCheckOverride.Trim()
            : ReadPackageCheckFromEngineList(gameDirectory);
        string resolvedEngineVersion = !string.IsNullOrWhiteSpace(engineVersion)
            ? engineVersion.Trim()
            : ReadText(Path.Combine(gameDirectory, NeteaseGamesPaths.BuiltVersionRelativePath));

        if (packageVersion > 0)
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageVersionFileName),
                packageVersion.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(packageCheck))
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageCheckFileName), packageCheck);
        }

        if (!string.IsNullOrWhiteSpace(latestEngineVersion))
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.LatestEngineVersionFileName),
                latestEngineVersion.Trim());
        }

        WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.FenbaoModeFileName), "0");
        WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.DxModeFileName), "dx12");
        WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.CurDriverFileName), "dx12");

        byte[] patchInfoBytes = NeteaseGamesCrypto.EncryptHexEnvelope(
            System.Text.Encoding.UTF8.GetBytes("{\"base\": [0, 0], \"common\": [0, 0]}"));
        WriteAtomicBytes(Path.Combine(patchDirectory, NeteaseGamesPaths.PatchInfoFileName), patchInfoBytes);

        if (packageVersion > 0 && patchVersion > 0)
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.GameVersionFileName),
                BuildGameVersionToken(resolvedEngineVersion, packageVersion, patchVersion));

            string versionDataJson = string.Create(CultureInfo.InvariantCulture,
                $"{{\"package_version\": {packageVersion}, \"patch_version\": \"{patchVersion}\"}}");
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.VersionDataFileName), versionDataJson);
            WriteAtomicText(Path.Combine(documentsDirectory, NeteaseGamesPaths.VersionDataFileName), versionDataJson);
        }

        if (patchVersion > 0)
        {
            WriteLauncherRecord(patchDirectory, patchVersion, manifest, gameDirectory);
        }
    }

    /// <summary>
    ///     Refreshes the engine-derived vendor bookkeeping files after an engine payload (mini-pack) update has been
    ///     moved into place on an existing installation.
    ///     <para>
    ///         Updates <c>pkgversion</c>, <c>pkgcheck</c>, <c>latest_engine_ver</c>, <c>gameversion</c> (engine hash
    ///         + package version + patch version), and both <c>LocalData\Patch\versiondata.json</c> and
    ///         <c>Documents\versiondata.json</c> (<c>package_version</c> and <c>patch_version</c>), while preserving
    ///         any unrelated client fields such as <c>engine_version</c> / <c>shader_version</c>.
    ///     </para>
    /// </summary>
    public static void RefreshEngineUpdateBookkeeping(
        string gameDirectory,
        long patchVersion,
        string? latestEngineVersion,
        string? engineVersion,
        long packageVersionOverride = 0,
        string? packageCheckOverride = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(gameDirectory);

        string patchDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.PatchDirectoryRelativePath);
        string documentsDirectory = Path.Combine(gameDirectory, NeteaseGamesPaths.DocumentsRelativePath);
        Directory.CreateDirectory(patchDirectory);
        Directory.CreateDirectory(documentsDirectory);

        long packageVersion = packageVersionOverride > 0
            ? packageVersionOverride
            : ReadPackageVersionFromEnginePayload(gameDirectory);
        string packageCheck = !string.IsNullOrWhiteSpace(packageCheckOverride)
            ? packageCheckOverride.Trim()
            : ReadPackageCheckFromEngineList(gameDirectory);
        string resolvedEngineVersion = !string.IsNullOrWhiteSpace(engineVersion)
            ? engineVersion.Trim()
            : ReadText(Path.Combine(gameDirectory, NeteaseGamesPaths.BuiltVersionRelativePath));

        if (packageVersion > 0)
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageVersionFileName),
                packageVersion.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrEmpty(packageCheck))
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageCheckFileName), packageCheck);
        }

        if (!string.IsNullOrWhiteSpace(latestEngineVersion))
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.LatestEngineVersionFileName),
                latestEngineVersion.Trim());
        }

        long effectivePackageVersion = packageVersion > 0
            ? packageVersion
            : ReadInt(Path.Combine(patchDirectory, NeteaseGamesPaths.PackageVersionFileName));
        long effectivePatchVersion = patchVersion > 0
            ? patchVersion
            : Read(gameDirectory).PatchVersion;

        if (effectivePackageVersion > 0 && effectivePatchVersion > 0)
        {
            WriteAtomicText(Path.Combine(patchDirectory, NeteaseGamesPaths.GameVersionFileName),
                BuildGameVersionToken(resolvedEngineVersion, effectivePackageVersion, effectivePatchVersion));
        }

        UpdateVersionDataFile(Path.Combine(patchDirectory, NeteaseGamesPaths.VersionDataFileName),
            effectivePackageVersion, effectivePatchVersion);
        UpdateVersionDataFile(Path.Combine(documentsDirectory, NeteaseGamesPaths.VersionDataFileName),
            effectivePackageVersion, effectivePatchVersion);
    }

    private static void UpdateVersionDataFile(string versionDataPath, long packageVersion, long patchVersion)
    {
        try
        {
            if (File.Exists(versionDataPath))
            {
                string json = File.ReadAllText(versionDataPath);
                if (packageVersion > 0)
                {
                    json = ReplaceJsonNumber(json, "\"package_version\"", packageVersion);
                }

                if (patchVersion > 0)
                {
                    json = ReplaceJsonString(json, "\"patch_version\"",
                        patchVersion.ToString(CultureInfo.InvariantCulture));
                }

                WriteAtomicText(versionDataPath, json);
            }
            else if (packageVersion > 0 && patchVersion > 0)
            {
                string versionDataJson = string.Create(CultureInfo.InvariantCulture,
                    $"{{\"package_version\": {packageVersion}, \"patch_version\": \"{patchVersion}\"}}");
                WriteAtomicText(versionDataPath, versionDataJson);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }
    }

    private static void WriteAtomicText(string path, string content)
    {
        string temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    private static void WriteAtomicBytes(string path, byte[] content)
    {
        string temporary = path + ".tmp";
        File.WriteAllBytes(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }

    /// <summary>
    ///     Writes <c>pkgversion</c> when a real value is known, leaving an existing file alone otherwise.
    /// </summary>
    /// <param name="patchDirectory">The <c>LocalData\Patch</c> directory.</param>
    /// <param name="packageVersion">The base package version, or 0 when it is not known.</param>
    public static void WritePackageVersionIfKnown(string patchDirectory, long packageVersion)
    {
        if (packageVersion <= 0)
        {
            return;
        }

        try
        {
            string path = Path.Combine(patchDirectory, NeteaseGamesPaths.PackageVersionFileName);
            string temporary = path + ".tmp";
            File.WriteAllText(temporary, packageVersion.ToString(CultureInfo.InvariantCulture));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            SharedStatic.InstanceLogger?.LogWarning(
                "[NeteaseGames] Could not write the package version: {Msg}", ex.Message);
        }
    }

    /// <summary>
    ///     Writes the launcher's own record (<c>patchmd5_windows64_normal.txt</c>) and refreshes the client's files.
    /// </summary>
    /// <param name="patchDirectory">The <c>LocalData\Patch</c> directory.</param>
    /// <param name="version">The version that was installed.</param>
    /// <param name="manifest">The remote manifest the installation was brought to (may be null).</param>
    /// <param name="gameDirectory">The root of the installation.</param>
    public static void WriteLauncherRecord(string patchDirectory, long version, string? manifest, string gameDirectory)
    {
        if (version <= 0)
        {
            return;
        }

        if (!string.IsNullOrWhiteSpace(manifest))
        {
            try
            {
                string record = BuildLauncherRecord(manifest, version);
                string path = Path.Combine(patchDirectory, NeteaseGamesPaths.PatchMd5FileName);
                byte[] encrypted = NeteaseGamesCrypto.EncryptHexEnvelope(System.Text.Encoding.UTF8.GetBytes(record));
                WriteAtomicBytes(path, encrypted);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                // A failed record write must not fail the update itself: `pkgversion` is already committed and
                // the version reader falls back to it.
                SharedStatic.InstanceLogger?.LogWarning(
                    "[NeteaseGames] Could not refresh the launcher record: {Msg}", ex.Message);
            }
        }

        // The client's own files are refreshed as well so that the game, the official launcher and this plugin
        // all report the same version. They are best effort: the game rewrites them on its next start.
        RefreshClientVersionFiles(patchDirectory, version, manifest, gameDirectory);
    }

    /// <summary>
    ///     Rebuilds the launcher record with the installed version in its fourth line, preserving the blank line
    ///     before the JSON body (<c>\n\n{</c>) that <c>ywzh.exe</c> requires to parse <c>@metadata@</c>.
    /// </summary>
    /// <param name="manifest">The remote manifest (decrypted text).</param>
    /// <param name="version">The installed version.</param>
    public static string BuildLauncherRecord(string manifest, long version)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifest);

        int bodyStart = manifest.IndexOf('{');
        string body = bodyStart >= 0 ? manifest[bodyStart..] : manifest;
        string header = bodyStart >= 0 ? manifest[..bodyStart] : string.Empty;

        // The launcher keeps the remote header verbatim: measured on 2026-10-23, line 0 of the on-disk record and
        // line 0 of the remote manifest are the same 17-digit stamp (`20261023122834919`), so it is the CONTENT
        // VERSION, not a sync timestamp. Replacing it with a local timestamp (which an earlier revision did)
        // destroyed the only record of which content directory the installation came from.
        string[] lines = header.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        string contentVersion = "0";
        if (lines.Length >= 1 && NeteaseGamesPatchManifest.IsContentVersion(lines[0]))
        {
            contentVersion = lines[0];
        }

        // Keep the manifest's own hash line when it is present; only the version changes.
        string hash = "0";
        if (lines.Length >= 2)
        {
            hash = lines[1];
        }

        // When the manifest already carries the installed version, keep its JSON body verbatim so distinct
        // per-channel fields (e.g. `@private_script_version@` differing from `@private_res_version@`) are never
        // clobbered. Only rewrite the version fields when the caller overrides the version.
        if (ReadPatchMd5Version(manifest) != version)
        {
            body = ReplaceJsonVersionField(body, "\"@private_res_version@\"", version);
            body = ReplaceJsonVersionField(body, "\"@private_patch_version@\"", version);
            body = ReplaceJsonVersionField(body, "\"@private_script_version@\"", version);
        }

        // Line 4 (between the version on line 3 and the JSON body on line 5) is ALWAYS a blank line in the
        // official OB_patchmd5_windows64_normal.txt and on-disk patchmd5_windows64_normal.txt. Stripping that
        // blank line shifts `{` onto line 4 and causes ywzh.exe's main-menu version check to reject the client
        // with "客户端版本过低" (verified via live A/B test on 2026-12-07).
        return $"{contentVersion}\n{hash}\n0\n{version}\n\n{body}";
    }

    /// <summary>
    ///     Replaces a JSON property whose value is either an unquoted integer (<c>6582435</c>) or a quoted numeric
    ///     string (<c>"6929939"</c>), preserving the original quoting style.
    /// </summary>
    private static string ReplaceJsonVersionField(string json, string property, long value)
    {
        int index = json.IndexOf(property, StringComparison.Ordinal);
        if (index < 0)
        {
            return json;
        }

        int colon = json.IndexOf(':', index);
        if (colon < 0)
        {
            return json;
        }

        int start = colon + 1;
        while (start < json.Length && char.IsWhiteSpace(json[start]))
        {
            start++;
        }

        if (start >= json.Length)
        {
            return json;
        }

        if (json[start] == '"')
        {
            int close = json.IndexOf('"', start + 1);
            if (close < 0)
            {
                return json;
            }

            return string.Concat(json.AsSpan(0, start + 1), value.ToString(CultureInfo.InvariantCulture), json.AsSpan(close));
        }

        int end = start;
        while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-'))
        {
            end++;
        }

        if (end == start)
        {
            return json;
        }

        return string.Concat(json.AsSpan(0, start), value.ToString(CultureInfo.InvariantCulture), json.AsSpan(end));
    }

    /// <summary>Replaces the number of a JSON property, leaving the text untouched when it is absent.</summary>
    private static string ReplaceJsonNumber(string json, string property, long value)
    {
        int index = json.IndexOf(property, StringComparison.Ordinal);
        if (index < 0)
        {
            return json;
        }

        int colon = json.IndexOf(':', index);
        if (colon < 0)
        {
            return json;
        }

        int start = colon + 1;
        while (start < json.Length && char.IsWhiteSpace(json[start]))
        {
            start++;
        }

        int end = start;
        while (end < json.Length && (char.IsDigit(json[end]) || json[end] == '-'))
        {
            end++;
        }

        if (end == start)
        {
            return json;
        }

        return string.Concat(json.AsSpan(0, start), value.ToString(CultureInfo.InvariantCulture), json.AsSpan(end));
    }

    /// <summary>
    ///     Refreshes the version files the game client maintains, so every consumer agrees on the version.
    /// </summary>
    /// <param name="patchDirectory">The <c>LocalData\Patch</c> directory.</param>
    /// <param name="version">The installed version.</param>
    /// <param name="manifest">The installed manifest (may be null).</param>
    /// <param name="gameDirectory">The root of the installation.</param>
    private static void RefreshClientVersionFiles(string patchDirectory, long version, string? manifest,
        string gameDirectory)
    {
        try
        {
            // `gameversion` is <channel>_<platform>_<hash>_<packageVersion>_<patchVersion>; only the last field
            // is ours to update.
            string gameVersionPath = Path.Combine(patchDirectory, NeteaseGamesPaths.GameVersionFileName);
            string gameVersion = ReadText(gameVersionPath);
            if (!string.IsNullOrEmpty(gameVersion))
            {
                int lastSeparator = gameVersion.LastIndexOf('_');
                if (lastSeparator > 0)
                {
                    string updated = string.Concat(gameVersion.AsSpan(0, lastSeparator + 1),
                        version.ToString(CultureInfo.InvariantCulture));
                    File.WriteAllText(gameVersionPath, updated);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best effort only.
        }

        // `versiondata.json` carries TWO independent versions and they must not be conflated:
        //
        //   package_version  6521279     the base package version (a different counter, `pkgversion`)
        //   patch_version    "6589318"   the patch version this update advanced
        //
        // Writing the patch version into `package_version` (which an earlier revision did) corrupts the
        // client's own bookkeeping: an update only advances the patch counter, never the base package one.
        // Measured on disk 2026-10-23: {"package_version":6521279,"patch_version":"6589318", ...}.
        string[] versionDataPaths =
        [
            Path.Combine(gameDirectory, NeteaseGamesPaths.DocumentsRelativePath, NeteaseGamesPaths.VersionDataFileName),
            Path.Combine(patchDirectory, NeteaseGamesPaths.VersionDataFileName)
        ];

        foreach (string versionDataPath in versionDataPaths)
        {
            try
            {
                if (!File.Exists(versionDataPath))
                {
                    continue;
                }

                string json = File.ReadAllText(versionDataPath);
                json = ReplaceJsonString(json, "\"patch_version\"", version.ToString(CultureInfo.InvariantCulture));
                WriteAtomicText(versionDataPath, json);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Best effort only.
            }
        }
    }

    /// <summary>Replaces the string value of a JSON property, leaving the text untouched when it is absent.</summary>
    private static string ReplaceJsonString(string json, string property, string value)
    {
        int index = json.IndexOf(property, StringComparison.Ordinal);
        if (index < 0)
        {
            return json;
        }

        int colon = json.IndexOf(':', index);
        if (colon < 0)
        {
            return json;
        }

        int open = json.IndexOf('"', colon + 1);
        if (open < 0)
        {
            return json;
        }

        int close = json.IndexOf('"', open + 1);
        if (close < 0)
        {
            return json;
        }

        return string.Concat(json.AsSpan(0, open + 1), value, json.AsSpan(close));
    }

    private static string ReadText(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path).Trim() : string.Empty;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static long ReadInt(string path)
    {
        string text = ReadText(path);
        return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0;
    }
}
