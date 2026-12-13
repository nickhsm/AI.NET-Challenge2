using System.Globalization;
using System.IO.Compression;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using TicketService.Domain.Entities;
using TicketService.Infrastructure.DbContexts;
using TicketService.Infrastructure.Exceptions;

namespace TicketService.Infrastructure.Seeder;

public class GtfsSeeder(TicketServiceDbContext db, ILogger<GtfsSeeder> logger)
{
    private const string FeedUrl = "https://gtfs.flatturtle.cloud/sncb-nmbs/_latest/sncb-nmbs-gtfs.zip";
    private static readonly HttpClient Http = new();
    private static readonly TimeSpan DefaultChangeTime = TimeSpan.FromMinutes(5);

    public async Task<GtfsSeedResult> SeedAsync(CancellationToken cancellationToken = default)
    {
        using var zipBuffer = new MemoryStream();
        await using (var feed = await Http.GetStreamAsync(FeedUrl, cancellationToken))
            await feed.CopyToAsync(zipBuffer, cancellationToken);
        zipBuffer.Position = 0;

        using var zip = new ZipArchive(zipBuffer, ZipArchiveMode.Read);

        logger.LogInformation("Reading stops");
        var stops = ReadStops(zip);
        var stationRows = stops.Where(s => s.LocationType == 1).ToList();
        var platformRows = stops.Where(s => s.LocationType == 0).ToList();
        logger.LogInformation("Read {Stations} stations and {Platforms} platforms", stationRows.Count, platformRows.Count);

        logger.LogInformation("Reading translations");
        var dutchNames = ReadDutchNames(zip);

        logger.LogInformation("Reading transfers");
        var stationIds = stationRows.Select((s, index) => (s.StopId, Id: index + 1))
            .ToDictionary(x => x.StopId, x => x.Id);
        var platformIds = platformRows.Select((p, index) => (p.StopId, Id: index + 1))
            .ToDictionary(x => x.StopId, x => x.Id);
        var (changeTimes, transfers) = ReadTransfers(zip, platformRows, stationIds, platformIds);

        var stations = stationRows
            .Select((s, index) => new Station
            {
                Id = index + 1,
                GtfsStopId = s.StopId,
                NameFr = s.Name,
                NameNl = dutchNames.GetValueOrDefault(s.Name, s.Name),
                Latitude = s.Latitude,
                Longitude = s.Longitude,
                MinChangeTime = changeTimes.TryGetValue(s.StopId, out var change) ? change : FallbackChangeTime(s.StopId)
            })
            .ToList();

        var platforms = platformRows
            .Select((p, index) => new Platform
            {
                Id = index + 1,
                GtfsStopId = p.StopId,
                StationId = stationIds.TryGetValue(p.ParentStation ?? "", out var stationId)
                    ? stationId
                    : throw new InvalidDataException($"Platform {p.StopId} has unknown parent station '{p.ParentStation}'."),
                Code = string.IsNullOrWhiteSpace(p.Code) ? null : p.Code
            })
            .ToList();

        logger.LogInformation("Reading routes");
        var routes = ReadRoutes(zip);
        var routeIds = routes.Select((r, index) => (r.GtfsRouteId, Id: index + 1))
            .ToDictionary(x => x.GtfsRouteId, x => x.Id);

        logger.LogInformation("Reading services");
        var serviceIds = ReadServiceIds(zip);
        var serviceIdMap = serviceIds.Select((id, index) => (id, Id: index + 1))
            .ToDictionary(x => x.id, x => x.Id);
        var services = serviceIds.Select((id, index) => new Service { Id = index + 1, GtfsServiceId = id }).ToList();

        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        if (connection.State != System.Data.ConnectionState.Open)
            await connection.OpenAsync(cancellationToken);

        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
        await EnsureNoTicketDataAsync(connection, transaction, cancellationToken);
        await TruncateTimetableAsync(connection, transaction, cancellationToken);

        var stationCount = 0;
        var platformCount = 0;
        var routeCount = 0;
        var tripCount = 0;
        var stopTimeCount = 0;
        var serviceCount = 0;
        var serviceDateCount = 0;
        var transferCount = 0;

        await Copy(connection, "Stations", "\"Id\", \"GtfsStopId\", \"NameNl\", \"NameFr\", \"Latitude\", \"Longitude\", \"MinChangeTime\"", cancellationToken, async (importer, ct) =>
        {
            foreach (var station in stations)
            {
                await importer.StartRowAsync(ct);
                await importer.WriteAsync(station.Id, ct);
                await importer.WriteAsync(station.GtfsStopId, ct);
                await importer.WriteAsync(station.NameNl, ct);
                await importer.WriteAsync(station.NameFr, ct);
                await importer.WriteAsync(station.Latitude, ct);
                await importer.WriteAsync(station.Longitude, ct);
                await importer.WriteAsync(station.MinChangeTime, ct);
                stationCount++;
            }
        });

        await Copy(connection, "Platforms", "\"Id\", \"GtfsStopId\", \"StationId\", \"Code\"", cancellationToken, async (importer, ct) =>
        {
            foreach (var platform in platforms)
            {
                await importer.StartRowAsync(ct);
                await importer.WriteAsync(platform.Id, ct);
                await importer.WriteAsync(platform.GtfsStopId, ct);
                await importer.WriteAsync(platform.StationId, ct);
                await importer.WriteAsync(platform.Code, NpgsqlDbType.Text, ct);
                platformCount++;
            }
        });

        await Copy(connection, "Routes", "\"Id\", \"GtfsRouteId\", \"ShortName\", \"LongName\", \"Type\"", cancellationToken, async (importer, ct) =>
        {
            foreach (var route in routes)
            {
                await importer.StartRowAsync(ct);
                await importer.WriteAsync(route.Id, ct);
                await importer.WriteAsync(route.GtfsRouteId, ct);
                await importer.WriteAsync(route.ShortName, ct);
                await importer.WriteAsync(route.LongName, ct);
                await importer.WriteAsync(route.Type, ct);
                routeCount++;
            }
        });

        await Copy(connection, "Services", "\"Id\", \"GtfsServiceId\"", cancellationToken, async (importer, ct) =>
        {
            foreach (var service in services)
            {
                await importer.StartRowAsync(ct);
                await importer.WriteAsync(service.Id, ct);
                await importer.WriteAsync(service.GtfsServiceId, ct);
                serviceCount++;
            }
        });

        logger.LogInformation("Importing trips");
        var tripIds = new Dictionary<string, int>();
        await Copy(connection, "Trips", "\"Id\", \"GtfsTripId\", \"RouteId\", \"ServiceId\", \"TrainNumber\", \"Headsign\"", cancellationToken, async (importer, ct) =>
        {
            using var csv = ReadCsv(zip, "trips.txt");
            while (csv.Read())
            {
                var gtfsTripId = csv.GetField("trip_id")!;
                var routeId = routeIds.TryGetValue(csv.GetField("route_id")!, out var foundRouteId)
                    ? foundRouteId
                    : throw new InvalidDataException($"Trip {gtfsTripId} has unknown route.");
                var serviceId = serviceIdMap.TryGetValue(csv.GetField("service_id")!, out var foundServiceId)
                    ? foundServiceId
                    : throw new InvalidDataException($"Trip {gtfsTripId} has unknown service.");

                await importer.StartRowAsync(ct);
                await importer.WriteAsync(++tripCount, ct);
                await importer.WriteAsync(gtfsTripId, ct);
                await importer.WriteAsync(routeId, ct);
                await importer.WriteAsync(serviceId, ct);
                await importer.WriteAsync(csv.GetField("trip_short_name")!, ct);
                await importer.WriteAsync(csv.GetField("trip_headsign")!, ct);
                tripIds[gtfsTripId] = tripCount;
            }
        });

        logger.LogInformation("Importing service dates");
        await Copy(connection, "ServiceDates", "\"ServiceId\", \"Date\"", cancellationToken, async (importer, ct) =>
        {
            using var csv = ReadCsv(zip, "calendar_dates.txt");
            while (csv.Read())
            {
                if (csv.GetField("exception_type") != "1") continue;
                if (!serviceIdMap.TryGetValue(csv.GetField("service_id")!, out var serviceId)) continue;

                await importer.StartRowAsync(ct);
                await importer.WriteAsync(serviceId, ct);
                await importer.WriteAsync(DateOnly.ParseExact(csv.GetField("date")!, "yyyyMMdd", CultureInfo.InvariantCulture), ct);
                serviceDateCount++;
            }
        });

        logger.LogInformation("Importing stop times");
        await Copy(connection, "StopTimes", "\"Id\", \"TripId\", \"PlatformId\", \"StopSequence\", \"ArrivalTime\", \"DepartureTime\", \"PickupType\", \"DropOffType\"", cancellationToken, async (importer, ct) =>
        {
            using var csv = ReadCsv(zip, "stop_times.txt");
            while (csv.Read())
            {
                var gtfsTripId = csv.GetField("trip_id")!;
                var gtfsStopId = csv.GetField("stop_id")!;

                await importer.StartRowAsync(ct);
                await importer.WriteAsync(++stopTimeCount, ct);
                await importer.WriteAsync(
                    tripIds.TryGetValue(gtfsTripId, out var tripId)
                        ? tripId
                        : throw new InvalidDataException($"Stop time for unknown trip {gtfsTripId}."), ct);
                await importer.WriteAsync(
                    platformIds.TryGetValue(gtfsStopId, out var platformId)
                        ? platformId
                        : throw new InvalidDataException($"Stop time for unknown platform {gtfsStopId}."), ct);
                await importer.WriteAsync(int.Parse(csv.GetField("stop_sequence")!, CultureInfo.InvariantCulture), ct);
                await importer.WriteAsync(ParseTime(csv.GetField("arrival_time")!), ct);
                await importer.WriteAsync(ParseTime(csv.GetField("departure_time")!), ct);
                await importer.WriteAsync(short.Parse(csv.GetField("pickup_type")!, CultureInfo.InvariantCulture), ct);
                await importer.WriteAsync(short.Parse(csv.GetField("drop_off_type")!, CultureInfo.InvariantCulture), ct);
            }
        });

        await Copy(connection, "Transfers", "\"FromPlatformId\", \"ToPlatformId\", \"MinTransferTime\"", cancellationToken, async (importer, ct) =>
        {
            foreach (var (from, to, time) in transfers)
            {
                await importer.StartRowAsync(ct);
                await importer.WriteAsync(from, ct);
                await importer.WriteAsync(to, ct);
                await importer.WriteAsync(time, ct);
                transferCount++;
            }
        });

        logger.LogInformation("Resetting identity sequences");
        foreach (var table in new[] { "Stations", "Platforms", "Routes", "Services", "Trips", "StopTimes" })
        {
            await using var command = new NpgsqlCommand(
                $"SELECT setval(pg_get_serial_sequence('\"{table}\"', 'Id'), (SELECT MAX(\"Id\") FROM \"{table}\"))",
                connection,
                transaction);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);

        var result = new GtfsSeedResult(stationCount, platformCount, routeCount, tripCount, stopTimeCount, serviceCount, serviceDateCount, transferCount);
        logger.LogInformation("Seeded GTFS: {@Counts}", result);
        return result;
    }

    private TimeSpan FallbackChangeTime(string stationId)
    {
        logger.LogWarning("Station {StationId} has no self-transfer row, using {Minutes} minute change time", stationId, DefaultChangeTime.TotalMinutes);
        return DefaultChangeTime;
    }

    private static async Task EnsureNoTicketDataAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        // The Tickets table does not exist yet; this guards the reseed once ticket data lands.
        await using var exists = new NpgsqlCommand("SELECT to_regclass('\"Tickets\"') IS NOT NULL", connection, transaction);
        if (await exists.ExecuteScalarAsync(cancellationToken) is not true) return;

        await using var count = new NpgsqlCommand("SELECT COUNT(*) FROM \"Tickets\"", connection, transaction);
        if ((long)(await count.ExecuteScalarAsync(cancellationToken))! > 0)
            throw new GtfsSeedConflictException("Ticket data exists; refusing to truncate the timetable.");
    }

    private static async Task TruncateTimetableAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "TRUNCATE \"StopTimes\", \"ServiceDates\", \"Transfers\", \"Trips\", \"Services\", \"Platforms\", \"Routes\", \"Stations\" RESTART IDENTITY CASCADE",
            connection,
            transaction);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task Copy(
        NpgsqlConnection connection,
        string table,
        string columns,
        CancellationToken cancellationToken,
        Func<NpgsqlBinaryImporter, CancellationToken, Task> writeRows)
    {
        await using var importer = await connection.BeginBinaryImportAsync($"COPY \"{table}\" ({columns}) FROM STDIN (FORMAT BINARY)", cancellationToken);
        await writeRows(importer, cancellationToken);
        await importer.CompleteAsync(cancellationToken);
    }

    // GTFS times exceed 24:00 (the feed goes up to 34:xx), which TimeSpan.Parse rejects.
    internal static TimeSpan ParseTime(string value)
    {
        var parts = value.Split(':');
        return new TimeSpan(
            int.Parse(parts[0], CultureInfo.InvariantCulture),
            int.Parse(parts[1], CultureInfo.InvariantCulture),
            int.Parse(parts[2], CultureInfo.InvariantCulture));
    }

    internal sealed record StopRow(
        string StopId,
        string? ParentStation,
        string? Code,
        string Name,
        double Latitude,
        double Longitude,
        int LocationType);

    internal static List<StopRow> ReadStops(ZipArchive zip)
    {
        var stops = new List<StopRow>();
        using var csv = ReadCsv(zip, "stops.txt");
        while (csv.Read())
        {
            stops.Add(new StopRow(
                csv.GetField("stop_id")!,
                csv.GetField("parent_station"),
                csv.GetField("platform_code"),
                csv.GetField("stop_name")!,
                double.Parse(csv.GetField("stop_lat")!, CultureInfo.InvariantCulture),
                double.Parse(csv.GetField("stop_lon")!, CultureInfo.InvariantCulture),
                int.Parse(csv.GetField("location_type")!, CultureInfo.InvariantCulture)));
        }
        return stops;
    }

    internal static Dictionary<string, string> ReadDutchNames(ZipArchive zip)
    {
        var names = new Dictionary<string, string>();
        using var csv = ReadCsv(zip, "translations.txt");
        while (csv.Read())
        {
            if (csv.GetField("table_name") != "stops") continue;
            if (csv.GetField("field_name") != "stop_name") continue;
            if (csv.GetField("language") != "nl") continue;
            names[csv.GetField("field_value")!] = csv.GetField("translation")!;
        }
        return names;
    }

    internal static (Dictionary<string, TimeSpan> ChangeTimes, List<(int From, int To, TimeSpan Time)> Transfers) ReadTransfers(
        ZipArchive zip,
        List<StopRow> platformRows,
        Dictionary<string, int> stationIds,
        Dictionary<string, int> platformIds)
    {
        var stationByPlatform = platformRows.ToDictionary(p => p.StopId, p => p.ParentStation!);
        var changeTimes = new Dictionary<string, TimeSpan>();
        var pairs = new Dictionary<(int From, int To), TimeSpan>();

        using var csv = ReadCsv(zip, "transfers.txt");
        while (csv.Read())
        {
            var from = csv.GetField("from_stop_id")!;
            var to = csv.GetField("to_stop_id")!;
            var time = TimeSpan.FromSeconds(int.Parse(csv.GetField("min_transfer_time")!, CultureInfo.InvariantCulture));

            if (from == to)
            {
                if (stationByPlatform.TryGetValue(from, out var stationId) && stationIds.ContainsKey(stationId))
                    changeTimes.TryAdd(stationId, time);
                continue;
            }

            if (!platformIds.TryGetValue(from, out var fromId) || !platformIds.TryGetValue(to, out var toId)) continue;
            pairs.TryAdd((fromId, toId), time);
        }

        return (changeTimes, pairs.Select(p => (p.Key.From, p.Key.To, p.Value)).ToList());
    }

    internal static List<Route> ReadRoutes(ZipArchive zip)
    {
        var routes = new List<Route>();
        using var csv = ReadCsv(zip, "routes.txt");
        while (csv.Read())
        {
            routes.Add(new Route
            {
                Id = routes.Count + 1,
                GtfsRouteId = csv.GetField("route_id")!,
                ShortName = csv.GetField("route_short_name")!,
                LongName = csv.GetField("route_long_name")!,
                Type = int.Parse(csv.GetField("route_type")!, CultureInfo.InvariantCulture)
            });
        }
        return routes;
    }

    internal static List<string> ReadServiceIds(ZipArchive zip)
    {
        var services = new HashSet<string>(StringComparer.Ordinal);
        using var csv = ReadCsv(zip, "trips.txt");
        while (csv.Read())
            services.Add(csv.GetField("service_id")!);
        return services.Order(StringComparer.Ordinal).ToList();
    }

    private static CsvReader ReadCsv(ZipArchive zip, string name)
    {
        var entry = zip.GetEntry(name) ?? throw new InvalidDataException($"GTFS feed is missing {name}.");
        var csv = new CsvReader(new StreamReader(entry.Open(), Encoding.UTF8), new CsvConfiguration(CultureInfo.InvariantCulture));
        csv.Read();
        csv.ReadHeader();
        return csv;
    }
}
