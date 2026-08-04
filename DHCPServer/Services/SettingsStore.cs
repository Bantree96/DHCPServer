using DHCPServer.Services.Models;
using System.IO;
using System.Text.Json;

namespace DHCPServer.Services;

public static class SettingsStore
{
    private const string FileName = "dhcpserver-settings.json";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public static string GetSettingsPath()
    {
        return Path.Combine(AppContext.BaseDirectory, FileName);
    }

    public static void Save(ServerSettingsFile settings)
    {
        var json = JsonSerializer.Serialize(settings, JsonOptions);
        File.WriteAllText(GetSettingsPath(), json);
    }

    public static ServerSettingsFile? Load()
    {
        var path = GetSettingsPath();
        if (!File.Exists(path))
        {
            return null;
        }

        return JsonSerializer.Deserialize<ServerSettingsFile>(File.ReadAllText(path), JsonOptions);
    }
}
