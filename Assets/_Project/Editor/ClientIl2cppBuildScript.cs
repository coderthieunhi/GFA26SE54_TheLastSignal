using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace TheLastSignal.Editor
{
    /// <summary>
    /// Builds Windows client players with the IL2CPP scripting backend for the Mono-vs-IL2CPP A/B test.
    /// Produces TWO players from the same commit:
    ///   - client-&lt;sha&gt;-il2cpp-diag    : Development + TLS_PERF_DIAG  (full BehaviourUpdate marker + sweep + growth)
    ///   - client-&lt;sha&gt;-il2cpp-release : non-Development + TLS_PERF_DIAG (shipping config; PlayerLoop-phase ms + FrameTiming still valid)
    /// The Standalone backend is flipped to IL2CPP for the builds and RESTORED to Mono in a finally block,
    /// so ProjectSettings is left unchanged in the repo. Command line (editor must be closed):
    ///
    ///   Unity.exe -batchmode -nographics -quit -projectPath &lt;proj&gt; \
    ///     -executeMethod TheLastSignal.Editor.ClientIl2cppBuildScript.BuildWindowsClientIl2cpp \
    ///     -logFile build_client_il2cpp.log
    /// </summary>
    public static class ClientIl2cppBuildScript
    {
        public static void BuildWindowsClientIl2cpp()
        {
            string sha = GetGitShortSha();

            var enabledScenes = new List<string>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
                if (scene.enabled) enabledScenes.Add(scene.path);

            if (enabledScenes.Count == 0)
            {
                Debug.LogError("[ClientIl2cppBuildScript] No enabled scenes in Build Settings — aborting.");
                if (Application.isBatchMode) EditorApplication.Exit(1);
                return;
            }

            NamedBuildTarget nbt = NamedBuildTarget.Standalone;
            ScriptingImplementation originalBackend = PlayerSettings.GetScriptingBackend(nbt);
            Debug.Log($"[ClientIl2cppBuildScript] original Standalone backend = {originalBackend}");

            bool diagOk = false, relOk = false;
            try
            {
                PlayerSettings.SetScriptingBackend(nbt, ScriptingImplementation.IL2CPP);
                Debug.Log("[ClientIl2cppBuildScript] Standalone backend -> IL2CPP");

                diagOk = BuildOne(sha, enabledScenes, "il2cpp-diag",
                    BuildOptions.Development, "Development + TLS_PERF_DIAG (IL2CPP)");

                relOk = BuildOne(sha, enabledScenes, "il2cpp-release",
                    BuildOptions.None, "Release + TLS_PERF_DIAG (IL2CPP)");
            }
            finally
            {
                PlayerSettings.SetScriptingBackend(nbt, originalBackend);
                AssetDatabase.SaveAssets();
                Debug.Log($"[ClientIl2cppBuildScript] Standalone backend restored -> {originalBackend}");
            }

            if (Application.isBatchMode)
                EditorApplication.Exit(diagOk && relOk ? 0 : 1);
        }

        private static bool BuildOne(string sha, List<string> scenes, string tag, BuildOptions opts, string desc)
        {
            string outDir = Path.Combine("Builds", "Client", $"client-{sha}-{tag}");
            string exePath = Path.Combine(outDir, "TheLastSignal.exe");
            Directory.CreateDirectory(outDir);

            var options = new BuildPlayerOptions
            {
                scenes = scenes.ToArray(),
                locationPathName = exePath,
                target = BuildTarget.StandaloneWindows64,
                subtarget = (int)StandaloneBuildSubtarget.Player,
                options = opts,
                extraScriptingDefines = new[] { "TLS_PERF_DIAG" }
            };

            Debug.Log($"[ClientIl2cppBuildScript] building {tag}: {desc} -> {exePath}");
            BuildReport report = BuildPipeline.BuildPlayer(options);
            bool ok = report.summary.result == BuildResult.Succeeded;

            try
            {
                File.WriteAllText(Path.Combine(outDir, "COMMIT.txt"),
                    $"commit: {sha}\n" +
                    $"built: {DateTime.Now:yyyy-MM-dd HH:mm:ss}\n" +
                    $"backend: IL2CPP\n" +
                    $"type: {desc}\n" +
                    $"result: {report.summary.result}\n" +
                    $"scenes: {string.Join(", ", scenes)}\n");
            }
            catch (Exception e) { Debug.LogWarning("[ClientIl2cppBuildScript] COMMIT.txt failed: " + e.Message); }

            if (ok)
                Debug.Log($"[ClientIl2cppBuildScript] Build succeeded ({tag}): {report.summary.totalSize} bytes, {report.summary.totalTime}. Output: {exePath}");
            else
                Debug.LogError($"[ClientIl2cppBuildScript] Build {report.summary.result} ({tag}) with {report.summary.totalErrors} error(s).");
            return ok;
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
