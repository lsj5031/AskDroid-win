using System.IO;
using System.Text.Json;

namespace AskDroid.Services;

internal sealed class AppSettings
{
    public string Hotkey { get; set; } = "Ctrl+Alt+D";
    public string Engine { get; set; } = "pi";
    public string DroidPath { get; set; } = "";
    public string PiPath { get; set; } = "";

    // "" = Droid's own default; model is a free-form id like "gpt-5.2" or "custom:…".
    public string Model { get; set; } = "";
    public string Reasoning { get; set; } = "";

    // "" = Droid default (read-only); the product default is high like the
    // original, scoped by the sandboxed working directory.
    public string Autonomy { get; set; } = "high";

    public string WorkingDirectory { get; set; } = "";
    public string ArchiveFolder { get; set; } = "";
    public bool Shield { get; set; } = true;
    public bool Topmost { get; set; } = true;

    public EngineKind SelectedEngine => EngineKindExtensions.Parse(Engine);

    public string ResolvedWorkingDirectory =>
        string.IsNullOrWhiteSpace(WorkingDirectory)
            ? Path.Combine(DefaultDataFolder, "workspace")
            : WorkingDirectory.Trim();

    private static string DefaultDataFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AskDroid");
}

internal static class AppSettingsService
{
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AskDroid");

    private static readonly string FilePath = Path.Combine(Folder, "settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), Options) ?? new AppSettings();
        }
        catch
        {
            // Corrupt settings fall back to defaults.
        }

        return new AppSettings();
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Options));
        }
        catch
        {
            // Persistence is best-effort; the app still works with in-memory settings.
        }
    }
}
