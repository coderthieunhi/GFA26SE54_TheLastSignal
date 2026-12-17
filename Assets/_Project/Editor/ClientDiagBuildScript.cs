using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TheLastSignal.Editor
{
    /// <summary>
    /// Builds a Windows client DIAGNOSTIC player: Development build + the TLS_PERF_DIAG scripting define
    /// (added via extraScriptingDefines, so ProjectSettings are never mutated and no editor recompile
    /// race occurs). Output goes to Builds/Client/client-&lt;sha&gt;-diag/ with a COMMIT.txt. Command line:
    ///
    ///   Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; \
    ///     -executeMethod TheLastSignal.Editor.ClientDiagBuildScript.BuildWindowsClientDiag \
    ///     -logFile build_client_diag.log
    ///
    /// The diagnostic code (Assets/_Project/Scripts/1_Core/Diagnostics/PerfDiag) only compiles when
    /// TLS_PERF_DIAG is defined, so normal builds never include it.
    /// </summary>
    public static class ClientDiagBuildScript
    {
        public static void BuildWindowsClientDiag()
        {
            string sha = GetGitShortSha();
            string outDir = Path.Combine("Builds", "Client", $"client-{sha}-diag");
            string exePath = Path.Combine(outDir, "TheLastSignal.exe");

            var enabledScenes = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
                if (scene.enabled) enabledScenes.Add(scene.path);

            if (enabledScenes.Count == 0)
            {
                Debug.LogError("[ClientDiagBuildScript] No enabled scenes in Build Settings — aborting.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            Directory.CreateDirectory(outDir);

            var options = new BuildPlayerOptions
            {
                scenes = enabledScenes.ToArray(),
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = BuildOptions.Development, // AllowDebugging removed: Script Debugging inflates Mono managed time (Step 1 measurement confound)
                extraScriptingDefines = new[] { "TLS_PERF_DIAG" }
            };

            Debug.Log($"[ClientDiagBuildScript] DIAG build sha={sha} -> {exePath} " +
                      $"(Development + TLS_PERF_DIAG) scenes: {string.Join(", ", enabledScenes)}");

            BuildReport report = BuildPipeline.BuildPlayer(options);

            try
            {
                File.WriteAllText(Path.Combine(outDir, "COMMIT.txt"),
                    $"commit: {sha}\n" +
                    $"built: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                    $"type: Development build, TLS_PERF_DIAG defined\n" +
                    $"result: {report.summary.result}\n" +
                    $"scenes: {string.Join(", ", enabledScenes)}\n");
            }
            catch (Exception e) { Debug.LogWarning("[ClientDiagBuildScript] COMMIT.txt failed: " + e.Message); }

            if (report.summary.result == BuildResult.Succeeded)
                Debug.Log($"[ClientDiagBuildScript] Build succeeded: {report.summary.totalSize} bytes, {report.summary.totalTime}. Output: {exePath}");
            else
                Debug.LogError($"[ClientDiagBuildScript] Build {report.summary.result} with {report.summary.totalErrors} error(s).");

            if (Application.isBatchMode)
                EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
        }

        private static string GetGitShortSha()
        {
            try
            {
                var psi = new ProcessStartInfo("git", "rev-parse --short HEAD")
                {
                    RedirectStandardOutput = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Directory.GetCurrentDirectory()
                };
                using (var p = Process.Start(psi))
                {
                    string outp = p.StandardOutput.ReadToEnd().Trim();
                    p.WaitForExit(5000);
                    if (!string.IsNullOrEmpty(outp)) return outp;
                }
            }
            catch { /* fall through */ }
            return DateTime.Now.ToString("yyyyMMdd-HHmmss");
        }
    }
}
