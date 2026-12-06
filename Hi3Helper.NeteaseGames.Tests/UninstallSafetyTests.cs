using System;
using System.IO;
using Hi3Helper.NeteaseGames.Core;
using Hi3Helper.NeteaseGames.Core.Management;
using Xunit;

namespace Hi3Helper.NeteaseGames.Tests;

/// <summary>
///     Uninstall removes only the objects the plugin owns. The game root may be shared with the official
///     launcher or contain user data, so a recursive delete of the root is never acceptable.
/// </summary>
public class UninstallSafetyTests
{
    private static string ScratchRoot()
    {
        string root = Path.Combine(AppContext.BaseDirectory, "scratch", "uninstall-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(root);
        return root;
    }

    [Fact]
    public void OwnedPaths_AreTheKnownInstallationObjects()
    {
        string root = ScratchRoot();
        try
        {
            string patch = Path.Combine(root, NeteaseGamesPaths.PatchDirectoryRelativePath);
            string engine = Path.Combine(root, "Engine");
            Directory.CreateDirectory(patch);
            Directory.CreateDirectory(engine);
            File.WriteAllText(Path.Combine(patch, "patchmd5_windows64_normal.txt"), "state");
            File.WriteAllText(Path.Combine(root, "Resources.mpk"), "payload");
            File.WriteAllText(Path.Combine(root, "user-notes.txt"), "keep");

            NeteaseGamesGameInstaller.RemoveManagedObjects(root);

            Assert.False(Directory.Exists(patch));
            Assert.False(Directory.Exists(engine));
            Assert.False(File.Exists(Path.Combine(root, "Resources.mpk")));
            Assert.True(File.Exists(Path.Combine(root, "user-notes.txt")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
