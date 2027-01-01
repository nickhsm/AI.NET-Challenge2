using System.Text.Json;
using TicketService.Contracts.Timetable;

namespace TicketService.API.StationPhotos;

public sealed class StationPhotoCatalog
{
    private const string ImageBaseUrl = "https://nhticketservicebot.blob.core.windows.net/images/";
    private static readonly StationPhotoDto Placeholder = new(ImageBaseUrl + "belgian-station-placeholder.png", null);
    private readonly Dictionary<string, Entry?> _entries;

    public StationPhotoCatalog()
    {
        using var catalog = typeof(StationPhotoCatalog).Assembly.GetManifestResourceStream("StationPhotos.Catalog.json")
            ?? throw new InvalidOperationException("Station photo catalog is missing.");
        _entries = JsonSerializer.Deserialize<Dictionary<string, Entry?>>(catalog, JsonSerializerOptions.Web)
            ?? throw new InvalidOperationException("Station photo catalog is empty.");
    }

    public StationPhotoDto? Find(string gtfsStopId)
    {
        // A null entry means the station was reviewed and uses the placeholder; an absent station is out of scope.
        if (!_entries.TryGetValue(gtfsStopId, out var entry)) return null;
        return entry is null ? Placeholder : new StationPhotoDto(ImageBaseUrl + entry.FileName, entry.Credit);
    }

    public StationPhotoDto FindOrPlaceholder(string gtfsStopId) => Find(gtfsStopId) ?? Placeholder;

    private sealed record Entry(string FileName, StationPhotoCreditDto Credit);
}
