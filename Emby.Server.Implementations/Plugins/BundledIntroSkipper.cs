// SlopTank modification notice: added or changed by SlopTank on 2026-11-03, 2026-11-04, 2026-11-15, 2026-12-27, 2026-12-28.
using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.Extensions.Logging;

namespace Emby.Server.Implementations.Plugins
{
    /// <summary>
    /// Installs the packaged Intro Skipper plugin on first run or over the active copy shipped in Showcellar 0.2.0.
    /// </summary>
    internal static class BundledIntroSkipper
    {
        private const string PluginName = "Intro Skipper";
        private const string AssemblyName = "IntroSkipper.dll";
        private const string ConfigurationFileName = "IntroSkipper.xml";

        private const string ShippedAssemblySha256 = "F5C10F3453D48BFA210C6C487C67FC3EE7CE4C96C51121B2A6608F8A923399E8";

        private const string DefaultConfiguration = "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n"
            + "<PluginConfiguration>\n"
            + "  <AutoDetectIntros>true</AutoDetectIntros>\n"
            + "  <ReanalyzeSettledSeasons>true</ReanalyzeSettledSeasons>\n"
            + "  <UpdateMediaSegments>true</UpdateMediaSegments>\n"
            + "  <ScanIntroduction>true</ScanIntroduction>\n"
            + "</PluginConfiguration>\n";

        private static readonly Guid PluginId = new Guid("c83d86bb-a1e0-4c35-a113-e2101cf4ee6b");

        /// <summary>
        /// Stages the bundled plugin before normal discovery selects the newest version.
        /// </summary>
        /// <param name="pluginsPath">The plugin discovery directory.</param>
        /// <param name="setupCompleted">Whether a missing plugin should stay uninstalled.</param>
        /// <param name="loadManifest">The server's standard plugin manifest loader.</param>
        /// <param name="logger">The plugin manager logger.</param>
        /// <param name="sourcePathOverride">An optional fully qualified bundled plugin path.</param>
        internal static void InstallIfNeeded(
            string pluginsPath,
            bool setupCompleted,
            Func<string, LocalPlugin> loadManifest,
            ILogger logger,
            string? sourcePathOverride = null)
        {
            if (sourcePathOverride is not null && !Path.IsPathFullyQualified(sourcePathOverride))
            {
                throw new InvalidDataException($"Bundled plugin path must be fully qualified: {sourcePathOverride}");
            }

            var sourcePath = sourcePathOverride ?? Path.Combine(AppContext.BaseDirectory, "defaults", "intro-skipper");
            if (!Directory.Exists(sourcePath))
            {
                if (sourcePathOverride is not null)
                {
                    throw new DirectoryNotFoundException($"Bundled plugin directory was not found: {sourcePath}");
                }

                return;
            }

            try
            {
                // Discovery groups versions by name and removes older directories. Respect
                // other installations, including disabled copies, before that cleanup runs.
                var installed = Directory.Exists(pluginsPath)
                    ? Directory.EnumerateDirectories(pluginsPath)
                        .Select(loadManifest)
                        .Where(plugin => plugin.Id.Equals(PluginId) || string.Equals(plugin.Name, PluginName, StringComparison.OrdinalIgnoreCase))
                        .ToArray()
                    : Array.Empty<LocalPlugin>();
                if (installed.Length > 1
                    || (installed.Length == 0 && setupCompleted)
                    || (installed.Length == 1 && !IsShippedCopy(installed[0])))
                {
                    return;
                }

                var sourcePlugin = loadManifest(sourcePath);
                ValidateBundle(sourcePath, sourcePlugin);
                if (installed.Length == 1 && sourcePlugin.Version <= installed[0].Version)
                {
                    return;
                }

                var destinationPath = Path.Combine(pluginsPath, PluginName + "_" + sourcePlugin.Manifest.Version);
                var profilePath = Directory.GetParent(Path.GetFullPath(pluginsPath))?.FullName
                    ?? throw new InvalidOperationException($"Plugin directory has no profile parent: {pluginsPath}");
                var stagingPath = Path.Combine(profilePath, ".intro-skipper-stage-" + Guid.NewGuid().ToString("N"));

                try
                {
                    CopyDirectory(sourcePath, stagingPath);
                    if (installed.Length == 0)
                    {
                        SeedConfiguration(Path.Combine(pluginsPath, "configurations", ConfigurationFileName), logger);
                    }

                    Directory.CreateDirectory(pluginsPath);
                    Directory.Move(stagingPath, destinationPath);
                }
                finally
                {
                    if (Directory.Exists(stagingPath))
                    {
                        try
                        {
                            Directory.Delete(stagingPath, recursive: true);
                        }
                        catch (IOException cleanupError)
                        {
                            logger.LogWarning(cleanupError, "Could not remove interrupted plugin staging at {Path}.", stagingPath);
                        }
                        catch (UnauthorizedAccessException cleanupError)
                        {
                            logger.LogWarning(cleanupError, "Access denied removing interrupted plugin staging at {Path}.", stagingPath);
                        }
                    }
                }
            }
#pragma warning disable CA1031 // Preserve the bundle failure and its path before startup reports it.
            catch (Exception exception)
#pragma warning restore CA1031
            {
                logger.LogError(exception, "Unable to install bundled Intro Skipper from {Path}.", sourcePath);
                throw;
            }
        }

        private static bool IsShippedCopy(LocalPlugin plugin)
        {
            var assembly = Path.Combine(plugin.Path, AssemblyName);
            if (!plugin.Id.Equals(PluginId)
                || !string.Equals(plugin.Name, PluginName, StringComparison.Ordinal)
                || plugin.Manifest.Version != "12.0.4.0"
                || plugin.Manifest.Status != PluginStatus.Active
                || !plugin.IsEnabledAndSupported
                || !File.Exists(assembly))
            {
                return false;
            }

            using var stream = File.OpenRead(assembly);
            return Convert.ToHexString(SHA256.HashData(stream)) == ShippedAssemblySha256;
        }

        private static void ValidateBundle(string sourcePath, LocalPlugin plugin)
        {
            if (!plugin.Id.Equals(PluginId))
            {
                throw new InvalidDataException($"Bundled plugin GUID is unexpected: {plugin.Id}");
            }

            if (!string.Equals(plugin.Name, PluginName, StringComparison.Ordinal))
            {
                throw new InvalidDataException($"Bundled plugin name is unexpected: {plugin.Name}");
            }

            if (!Version.TryParse(plugin.Manifest.Version, out _)
                || !Version.TryParse(plugin.Manifest.TargetAbi, out _)
                || plugin.Manifest.Status != PluginStatus.Active)
            {
                throw new InvalidDataException("Bundled plugin manifest has an invalid version, target ABI, or status.");
            }

            if ((plugin.Manifest.Assemblies.Count > 0
                    && !plugin.Manifest.Assemblies.Any(assembly => string.Equals(assembly, AssemblyName, StringComparison.OrdinalIgnoreCase)))
                || !File.Exists(Path.Combine(sourcePath, AssemblyName)))
            {
                throw new InvalidDataException($"Bundled plugin manifest or payload is missing {AssemblyName}.");
            }

            if (!plugin.IsEnabledAndSupported)
            {
                throw new InvalidDataException($"Bundled plugin target ABI {plugin.Manifest.TargetAbi} is not supported.");
            }
        }

        private static void SeedConfiguration(string configurationPath, ILogger logger)
        {
            if (File.Exists(configurationPath))
            {
                return;
            }

            var configurationDirectory = Path.GetDirectoryName(configurationPath)
                ?? throw new InvalidOperationException($"Configuration path has no parent: {configurationPath}");
            Directory.CreateDirectory(configurationDirectory);
            var temporaryPath = configurationPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporaryPath, DefaultConfiguration);
                try
                {
                    File.Move(temporaryPath, configurationPath);
                }
                catch (IOException exception) when (File.Exists(configurationPath))
                {
                    logger.LogDebug(exception, "Retaining Intro Skipper settings created by another startup writer at {Path}.", configurationPath);
                }
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        private static void CopyDirectory(string sourcePath, string destinationPath)
        {
            var sourceAttributes = File.GetAttributes(sourcePath);
            if ((sourceAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException($"Bundled plugin contains a reparse point: {sourcePath}");
            }

            Directory.CreateDirectory(destinationPath);
            foreach (var sourceFile in Directory.EnumerateFiles(sourcePath, "*", SearchOption.TopDirectoryOnly))
            {
                var attributes = File.GetAttributes(sourceFile);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Bundled plugin contains a reparse point: {sourceFile}");
                }

                File.Copy(sourceFile, Path.Combine(destinationPath, Path.GetFileName(sourceFile)));
            }

            foreach (var sourceDirectory in Directory.EnumerateDirectories(sourcePath, "*", SearchOption.TopDirectoryOnly))
            {
                if ((File.GetAttributes(sourceDirectory) & FileAttributes.ReparsePoint) != 0)
                {
                    throw new InvalidDataException($"Bundled plugin contains a reparse point: {sourceDirectory}");
                }

                CopyDirectory(sourceDirectory, Path.Combine(destinationPath, Path.GetFileName(sourceDirectory)));
            }
        }
    }
}
