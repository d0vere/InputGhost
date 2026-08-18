using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace InputGhost
{
    public static class ConfigManager
    {
        private static readonly string ConfigDirectory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "InputGhost");

        private static readonly string ConfigFilePath = Path.Combine(ConfigDirectory, "config.json");
        private static readonly string LegacyConfigFilePath = Path.Combine(AppContext.BaseDirectory, "config.json");

        public static AppConfig Load()
        {
            try
            {
                MigrateLegacyConfigIfNeeded();

                if (!File.Exists(ConfigFilePath))
                    return new AppConfig();

                string json = File.ReadAllText(ConfigFilePath);
                AppConfig config = JsonSerializer.Deserialize<AppConfig>(json) ?? new AppConfig();
                Normalize(config);
                return config;
            }
            catch
            {
                return new AppConfig();
            }
        }

        public static void Save(AppConfig config)
        {
            try
            {
                Normalize(config);
                Directory.CreateDirectory(ConfigDirectory);

                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };

                string json = JsonSerializer.Serialize(config, options);
                File.WriteAllText(ConfigFilePath, json);
            }
            catch
            {
                // Configuration persistence must never interrupt InputGhost operation.
            }
        }

        private static void Normalize(AppConfig config)
        {
            config.InputDirectorPath ??= string.Empty;

            if (config.ApplicationProfiles == null)
            {
                config.ApplicationProfiles =
                    new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                return;
            }

            if (!ReferenceEquals(config.ApplicationProfiles.Comparer, StringComparer.OrdinalIgnoreCase))
            {
                config.ApplicationProfiles = new Dictionary<string, string>(
                    config.ApplicationProfiles,
                    StringComparer.OrdinalIgnoreCase);
            }
        }

        private static void MigrateLegacyConfigIfNeeded()
        {
            if (File.Exists(ConfigFilePath) || !File.Exists(LegacyConfigFilePath))
                return;

            Directory.CreateDirectory(ConfigDirectory);
            File.Copy(LegacyConfigFilePath, ConfigFilePath, overwrite: false);
        }
    }
}
