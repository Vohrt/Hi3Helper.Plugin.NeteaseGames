using System;
using System.IO;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Fresh installation is blocked until the vendor's shard layout and bookkeeping are both authoritative.
///     A plan with all resource bytes but a custom layout is not a completed installation: the game repairs it
///     with a long first-start pass and re-downloads the shader pool.
/// </summary>
public class FreshInstallGuardTests
{
    [Fact]
    public void Plan_CarriesTheFreshInstallFlag()
    {
        NeteaseGamesDownloadPlan plan = new() { IsFreshInstallUnsupported = true };

        Assert.True(plan.IsFreshInstallUnsupported);
    }

    [Fact]
    public void Plan_DoesNotClaimAVerifiedVendorLayoutByDefault()
    {
        Assert.False(new NeteaseGamesDownloadPlan().IsVendorLayoutVerified);
    }

    [Fact]
    public void Plan_CanCarryAuthoritativeVendorIdentity()
    {
        NeteaseGamesDownloadPlan plan = new()
        {
            IsVendorLayoutVerified = true,
            PackageVersion = 6521279
        };

        Assert.True(plan.IsVendorLayoutVerified);
        Assert.Equal(6521279, plan.PackageVersion);
    }

    [Fact]
    public void Plan_DistinguishesAnUnavailableRemoteListFromAnEmptyPlan()
    {
        // An empty plan means "nothing to do"; an unavailable list means "unknown". Conflating them made the
        // installer report a healthy installation it never verified.
        NeteaseGamesDownloadPlan empty = new();
        Assert.True(empty.IsEmpty);
        Assert.False(empty.IsRemoteListUnavailable);

        NeteaseGamesDownloadPlan unknown = new() { IsRemoteListUnavailable = true };
        Assert.True(unknown.IsEmpty);
        Assert.True(unknown.IsRemoteListUnavailable);
    }
}

/// <summary>
///     Only the packages of the mpk sections are downloadable objects; the indexes are classified separately so
///     they are written last.
/// </summary>
public class PackageClassificationTests
{
    [Theory]
    [InlineData("script.mpkinfo", true)]
    [InlineData("s_file.mpkinfo", true)]
    [InlineData("indep.mpkinfo", true)]
    [InlineData("Patch1000.mpk", false)]
    [InlineData("Patch2000.mpk", false)]
    public void IndexDetection(string name, bool expected)
    {
        Assert.Equal(expected, NeteaseGamesGameInstaller.IsPackageIndex(name));
    }
}
