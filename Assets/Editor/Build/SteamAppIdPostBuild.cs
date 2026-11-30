using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

// Copies steam_appid.txt (the dev AppID, 480) next to the player of a DEVELOPMENT standalone build, so the build can
// start Steam without being launched from the Steam client. Release builds never get it (S20: own AppID,
// SteamAPI.RestartAppIfNecessary).
public sealed class SteamAppIdPostBuild : IPostprocessBuildWithReport
{
    public const string FileName = "steam_appid.txt";

    public int callbackOrder => 0;

    public void OnPostprocessBuild(BuildReport report)
    {
        if ((report.summary.options & BuildOptions.Development) == 0) return;
        BuildTarget target = report.summary.platform;
        if (target != BuildTarget.StandaloneWindows64 && target != BuildTarget.StandaloneLinux64
            && target != BuildTarget.StandaloneOSX) return;

        string source = Path.Combine(Directory.GetParent(Application.dataPath).FullName, FileName);
        if (!File.Exists(source))
        {
            Debug.LogWarning(FileName + " not found in the project root; the development build will not start Steam.");
            return;
        }
        // outputPath is the executable (Windows, Linux) or the .app bundle (macOS): the file goes into its folder.
        string folder = Path.GetDirectoryName(report.summary.outputPath);
        if (string.IsNullOrEmpty(folder)) return;
        File.Copy(source, Path.Combine(folder, FileName), true);
    }
}
