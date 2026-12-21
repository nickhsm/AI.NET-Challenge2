using System.IO.Compression;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using TicketService.Infrastructure.Exceptions;
using TicketService.Infrastructure.Seeder;

namespace TicketService.Tests;

public class GtfsSeederTests
{
    [Theory]
    [InlineData("00:00:00", 0, 0, 0)]
    [InlineData("25:10:00", 25, 10, 0)]
    [InlineData("34:59:59", 34, 59, 59)]
    public void ParseTime_KeepsHoursPastMidnight(string value, int hours, int minutes, int seconds)
    {
        Assert.Equal(new TimeSpan(hours, minutes, seconds), GtfsSeeder.ParseTime(value));
    }

    [Fact]
    public void ReadStops_SkipsHeaderAndReadsEveryRow()
    {
        using var zip = Zip(("stops.txt", """
            stop_id,parent_station,platform_code,stop_name,stop_lat,stop_lon,location_type
            S1,,,Antwerpen-Centraal,51.2172,4.4211,1
            s1,S1,1,Antwerpen-Centraal,51.2172,4.4211,0
            """));

        var stops = GtfsSeeder.ReadStops(zip);

        Assert.Equal(2, stops.Count);
        Assert.Equal("S1", stops[0].StopId);
        // CsvHelper yields "" for an empty GTFS cell, so stations do not get a null parent.
        Assert.Equal(string.Empty, stops[0].ParentStation);
        Assert.Equal("S1", stops[1].ParentStation);
        Assert.Equal(51.2172, stops[1].Latitude);
    }

    [Fact]
    public void ReadTransfers_KeepsFirstTimePerStationAndPair()
    {
        using var zip = Zip(("transfers.txt", """
            from_stop_id,to_stop_id,min_transfer_time
            s1,s1,300
            s1,s1,600
            s3,s3,60
            s1,s2,120
            s1,s2,240
            s1,unknown,60
            """));

        List<GtfsSeeder.StopRow> platforms =
        [
            new("s1", "S1", "1", "Antwerpen-Centraal", 51.2172, 4.4211, 0),
            new("s2", "S1", "2", "Antwerpen-Centraal", 51.2172, 4.4211, 0),
            new("s3", "S2", "1", "Antwerpen-Berchem", 51.1994, 4.4333, 0)
        ];

        var (changeTimes, transfers) = GtfsSeeder.ReadTransfers(
            zip,
            platforms,
            stationIds: new Dictionary<string, int> { ["S1"] = 10, ["S2"] = 20 },
            platformIds: new Dictionary<string, int> { ["s1"] = 100, ["s2"] = 101, ["s3"] = 102 });

        Assert.Equal(TimeSpan.FromMinutes(5), changeTimes["S1"]);
        Assert.Equal(TimeSpan.FromMinutes(1), changeTimes["S2"]);
        Assert.Equal(2, changeTimes.Count);
        Assert.Equal((100, 101, TimeSpan.FromMinutes(2)), Assert.Single(transfers));
    }

    private static ZipArchive Zip(params (string Name, string Content)[] entries)
    {
        var buffer = new MemoryStream();
        using (var writer = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                using var stream = writer.CreateEntry(name).Open();
                var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(content);
                stream.Write(bytes);
            }
        }

        buffer.Position = 0;
        return new ZipArchive(buffer, ZipArchiveMode.Read);
    }
}

public class GtfsReseedTests(TestDatabase database) : IClassFixture<TestDatabase>
{
    [Fact]
    public async Task Reseed_RefusesToCascadeIntoAnUnlistedDependentTable()
    {
        await using var db = database.NewContext();
        await db.Database.OpenConnectionAsync();
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var dependent = new NpgsqlCommand(
            "CREATE TABLE \"TimetableDependent\" (\"StationId\" integer REFERENCES \"Stations\" (\"Id\"))",
            connection, transaction);
        await dependent.ExecuteNonQueryAsync();

        await Assert.ThrowsAsync<GtfsSeedConflictException>(() =>
            GtfsSeeder.TruncateTimetableAsync(connection, transaction, CancellationToken.None));
    }
}
