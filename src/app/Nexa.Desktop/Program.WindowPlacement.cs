using System.Text.Json;
using System.Text.Json.Nodes;
using Nexa.Services.Files;
using Nexa.Xsr.Renderer.Backend.Avalonia;

namespace Nexa.Desktop;

internal static partial class Program
{
    private const string PlacementFile = "window.json";

    internal static async Task<AvaloniaUiWindowPlacement?> ReadWindowPlacementAsync(AppFolders folders)
    {
        try
        {
            var files = new SafeFilePort(folders, 1024);
            if (await files.TryReadBytesAsync(FolderNames.Settings, PlacementFile).ConfigureAwait(false) is not { } bytes)
                return null;
            using var document = JsonDocument.Parse(bytes);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("schema", out var schema) && schema.TryGetInt32(out int version) && version == 1
                && root.TryGetProperty("width", out var width) && width.TryGetDouble(out double w)
                && root.TryGetProperty("height", out var height) && height.TryGetDouble(out double h)
                && root.TryGetProperty("maximized", out var maximized) && maximized.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                var placement = new AvaloniaUiWindowPlacement(w, h, maximized.GetBoolean());
                if (placement.IsValid) return placement;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or InvalidOperationException)
        { /* An invalid or unavailable local window preference must never block startup. */ }
        return null;
    }

    internal static Task SaveWindowPlacementAsync(AppFolders folders, AvaloniaUiWindowPlacement placement)
    {
        if (!placement.IsValid) return Task.CompletedTask;
        var record = new JsonObject
        {
            ["schema"] = 1,
            ["width"] = placement.Width,
            ["height"] = placement.Height,
            ["maximized"] = placement.Maximized,
        };
        return new SafeFilePort(folders, 1024).WriteTextAsync(FolderNames.Settings, PlacementFile, record.ToJsonString());
    }
}
