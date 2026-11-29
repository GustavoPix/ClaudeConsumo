using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClaudeConsumo;

public enum WidgetPosition { Right, Left }

/// <summary>Preferências do usuário, em %LOCALAPPDATA%\ClaudeConsumo\settings.json.</summary>
public sealed record AppSettings(WidgetPosition Position = WidgetPosition.Right)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() },
    };

    private static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeConsumo", "settings.json");

    public static AppSettings Current { get; set; } = Load();

    private static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Json) ?? new();
        }
        catch { /* arquivo inválido: usa o padrão */ }
        return new();
    }

    public static void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, Json));
        }
        catch { /* preferência não salva não impede o uso */ }
    }
}
