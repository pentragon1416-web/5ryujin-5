using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;

namespace Goryujin.Editor
{
    /// <summary>
    /// Creates the WebGL folder that is uploaded to /games/5ryujin-6/.
    /// </summary>
    public static class WebGLBuild
    {
        [MenuItem("Build/Goryujin WebGL")]
        public static void Build()
        {
            string outputPath = GetCommandLineValue("-webglOutputPath") ?? GetDefaultOutputPath();
            outputPath = Path.GetFullPath(outputPath);

            string[] scenes = EditorBuildSettings.scenes
                .Where(scene => scene.enabled)
                .Select(scene => scene.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                throw new InvalidOperationException("WebGL build has no enabled scenes.");
            }

            ConfigureForSharedHosting();
            Directory.CreateDirectory(outputPath);

            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputPath,
                target = BuildTarget.WebGL,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            if (report.summary.result != BuildResult.Succeeded)
            {
                throw new InvalidOperationException(
                    $"WebGL build failed: {report.summary.result} " +
                    $"({report.summary.totalErrors} errors)");
            }

            UnityEngine.Debug.Log(
                $"WebGL build completed: {outputPath} " +
                $"({report.summary.totalSize:N0} bytes)");
        }

        private static void ConfigureForSharedHosting()
        {
            PlayerSettings.WebGL.template = "PROJECT:Goryujin";

            // Sakura's shared hosting does not add Content-Encoding for Unity's
            // pre-compressed .unityweb files. An uncompressed build avoids that
            // server dependency and is the most reliable option for this site.
            PlayerSettings.WebGL.compressionFormat = WebGLCompressionFormat.Disabled;
            PlayerSettings.WebGL.decompressionFallback = false;

            // Keep every upload cache-safe without relying on WordPress/browser
            // cache deletion, and avoid IndexedDB retaining an older data file.
            PlayerSettings.WebGL.nameFilesAsHashes = true;
            PlayerSettings.WebGL.dataCaching = false;
        }

        private static string GetDefaultOutputPath()
        {
            string projectRoot = Path.GetDirectoryName(UnityEngine.Application.dataPath);
            return Path.Combine(projectRoot, "Builds", "5ryujin-6");
        }

        private static string GetCommandLineValue(string key)
        {
            string[] args = Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], key, StringComparison.OrdinalIgnoreCase))
                {
                    return args[i + 1];
                }
            }

            return null;
        }
    }
}
