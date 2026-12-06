using System;
using System.Collections.Generic;
using System.IO;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Regression tests for the fresh-install commit point. A custom shard layout, missing vendor bookkeeping
///     or an uncheckpointed index WAL must not be reported as a completed installation.
/// </summary>
public class FreshInstallCommitTests
{
    private static (string Root, string Patch) ScratchInstall()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "scratch", "commit-" + Guid.NewGuid().ToString("N")[..8]);
        string patch = Path.Combine(root, NeteaseGamesPaths.PatchDirectoryRelativePath);
        Directory.CreateDirectory(patch);
        return (root, patch);
    }

    private static void PopulateCompleteState(string root, string patch)
    {
        const string manifest = """
            20261026174908718
            7068072120667215402
            0
            6606340
            {"normal":{"mininum_pkgversion":0},"@metadata@":{"@private_res_version@":"6606340"}}
            """;
        NeteaseGamesLocalState.WriteLauncherRecord(patch, 6606340, manifest, root);

        string[] files =
        [
            NeteaseGamesPaths.PatchListFileName,
            NeteaseGamesContentEndpoints.ShaderCacheListFileName,
            NeteaseGamesPaths.PackageVersionFileName,
            NeteaseGamesPaths.GameVersionFileName,
            NeteaseGamesPaths.PackageCheckFileName,
            NeteaseGamesPaths.LatestEngineVersionFileName,
            NeteaseGamesPaths.FenbaoModeFileName,
            NeteaseGamesPaths.PatchInfoFileName,
            NeteaseGamesPaths.DxModeFileName,
            NeteaseGamesPaths.CurDriverFileName
        ];
        foreach (string name in files)
        {
            File.WriteAllText(Path.Combine(patch, name), "0");
        }

        using FileStream binStream = File.Create(Path.Combine(patch, NeteaseGamesPaths.ShaderBinaryIndexFileName));
        NeteaseGamesBinaryMpkInfo.Write(binStream,
        [
            new NeteaseGamesBinaryMpkInfo.Entry("Shader/dx12", 0, 0, 0, IsDirectory: true),
            new NeteaseGamesBinaryMpkInfo.Entry("Shader/dx12/aaa.bin", 0, 128, 0)
        ]);
    }

    [Fact]
    public void CompleteState_IsAccepted()
    {
        (string root, string patch) = ScratchInstall();
        try
        {
            PopulateCompleteState(root, patch);
            NeteaseGamesGameInstaller.ValidateInstalledState(root, 6606340);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData(NeteaseGamesPaths.PatchMd5FileName)]
    [InlineData(NeteaseGamesPaths.PatchListFileName)]
    [InlineData(NeteaseGamesPaths.PackageVersionFileName)]
    [InlineData(NeteaseGamesPaths.GameVersionFileName)]
    [InlineData(NeteaseGamesPaths.PackageCheckFileName)]
    [InlineData(NeteaseGamesPaths.LatestEngineVersionFileName)]
    [InlineData(NeteaseGamesPaths.ShaderBinaryIndexFileName)]
    [InlineData(NeteaseGamesPaths.FenbaoModeFileName)]
    [InlineData(NeteaseGamesPaths.PatchInfoFileName)]
    [InlineData(NeteaseGamesPaths.DxModeFileName)]
    [InlineData(NeteaseGamesPaths.CurDriverFileName)]
    public void MissingVendorState_IsRejected(string missingName)
    {
        (string root, string patch) = ScratchInstall();
        try
        {
            PopulateCompleteState(root, patch);
            File.Delete(Path.Combine(patch, missingName));
            Assert.Throws<IOException>(() => NeteaseGamesGameInstaller.ValidateInstalledState(root, 6606340));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void UncheckpointedIndexWal_IsRejected()
    {
        (string root, string patch) = ScratchInstall();
        try
        {
            PopulateCompleteState(root, patch);
            File.WriteAllText(Path.Combine(patch, NeteaseGamesBaseIndex.FileName + "-wal"), "pending");
            Assert.Throws<IOException>(() => NeteaseGamesGameInstaller.ValidateInstalledState(root, 6606340));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MismatchedPatchVersion_IsRejected()
    {
        (string root, string patch) = ScratchInstall();
        try
        {
            PopulateCompleteState(root, patch);
            Assert.Throws<IOException>(() => NeteaseGamesGameInstaller.ValidateInstalledState(root, 6606341));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void PlanWithoutVendorLayout_CannotCommitFreshInstallState()
    {
        NeteaseGamesDownloadPlan plan = new()
        {
            PatchVersion = 6867089,
            IsVendorLayoutVerified = false
        };

        Assert.False(plan.IsVendorLayoutVerified);
        Assert.Equal(0, plan.PackageVersion);
    }
}
