using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace TheLastSignal.Editor
{
    /// <summary>
    /// Headless Windows client build, invokable via -executeMethod without the Editor already open
    /// (used during the FPS investigation to rebuild/retest without an Editor instance competing for
    /// CPU/GPU with the running player).
    /// </summary>
    public static class ClientBuildScript
    {
        private const string OutputDirectory = "Builds/Client/Windows";
        private const string ExecutableName = "TheLastSignal.exe";

        [MenuItem("TheLastSignal/Build/Windows Client")]
        public static void BuildWindowsClient()
        {
            List<string> enabledScenes = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled)
                {
                    enabledScenes.Add(scene.path);
                }
            }

            if (enabledScenes.Count == 0)
            {
                Debug.LogError("[ClientBuildScript] No enabled scenes in Build Settings — aborting.");
                return;
            }

            Directory.CreateDirectory(OutputDirectory);
            string outputPath = Path.Combine(OutputDirectory, ExecutableName);

            BuildPlayerOptions options = new BuildPlayerOptions
            {
                scenes = enabledScenes.ToArray(),
                locationPathName = outputPath,
                target = BuildTarget.StandaloneWindows64,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.None
            };

            Debug.Log($"[ClientBuildScript] Building Windows Client -> {outputPath} with scenes: {string.Join(", ", enabledScenes)}");

            BuildReport report = BuildPipeline.BuildPlayer(options);

            if (report.summary.result == BuildResult.Succeeded)
            {
                Debug.Log($"[ClientBuildScript] Build succeeded: {report.summary.totalSize} bytes, {report.summary.totalTime}. Output: {outputPath}");
            }
            else
            {
                Debug.LogError($"[ClientBuildScript] Build {report.summary.result} with {report.summary.totalErrors} error(s). See the Console for details.");
            }

            if (Application.isBatchMode)
            {
                EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
            }
        }
    }
}
