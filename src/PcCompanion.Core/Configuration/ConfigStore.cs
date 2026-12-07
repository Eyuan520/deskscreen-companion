using System.Text.Json;
using PcCompanion.Core.Protocol;

namespace PcCompanion.Core.Configuration;

public static class ConfigStore
{
    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "DesktopCompanion",
        "config.json");

    public static ConfigLoadResult Load(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return new ConfigLoadResult(new PcCompanionConfig(), null);
            }

            var json = File.ReadAllText(path);
            var config = JsonSerializer.Deserialize<PcCompanionConfig>(json, ProtocolJson.Options)
                ?? new PcCompanionConfig();
            return new ConfigLoadResult(config, null);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            return new ConfigLoadResult(new PcCompanionConfig(), ex.Message);
        }
    }

    public static void Save(string path, PcCompanionConfig config)
    {
        var fullPath = Path.GetFullPath(path);
        var directory = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temporaryPath = fullPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            var json = JsonSerializer.Serialize(config, ProtocolJson.Options);
            File.WriteAllText(temporaryPath, json, new System.Text.UTF8Encoding(false));
            File.Move(temporaryPath, fullPath, true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}
