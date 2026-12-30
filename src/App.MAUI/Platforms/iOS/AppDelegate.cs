#pragma warning disable CA1711 // iOS AppDelegate names should end in 'Delegate'

using Foundation;
using Microsoft.Data.Sqlite;
using UIKit;

namespace App.MAUI;

[Register("AppDelegate")]
public class AppDelegate : MauiUIApplicationDelegate
{
    private const string LocalBoardDbFileName = "habitinator-board-local.db";

    protected override MauiApp CreateMauiApp()
    {
        ProtectLocalDatabaseFiles();
        return MauiProgram.CreateMauiApp();
    }

    public override void DidEnterBackground(UIApplication application)
    {
        // Release pooled SQLite file handles before suspension to avoid 0xdead10cc termination.
        SqliteConnection.ClearAllPools();
        ProtectLocalDatabaseFiles();
        base.DidEnterBackground(application);
    }

    private static void ProtectLocalDatabaseFiles()
    {
        var dbBasePath = Path.Combine(FileSystem.AppDataDirectory, LocalBoardDbFileName);
        foreach (var suffix in new[] { string.Empty, "-wal", "-shm" })
        {
            var path = dbBasePath + suffix;
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                var attributes = new NSFileAttributes
                {
                    ProtectionKey = NSFileProtection.CompleteUntilFirstAuthentication
                };
                NSFileManager.DefaultManager.SetAttributes(attributes, path, out _);
            }
            catch
            {
                // Best effort; do not block app startup or backgrounding.
            }
        }
    }
}
