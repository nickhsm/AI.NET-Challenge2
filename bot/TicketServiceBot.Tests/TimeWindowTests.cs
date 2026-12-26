using TicketServiceBot.Core;

namespace TicketServiceBot.Tests;

public class TimeWindowTests
{
    [Fact]
    public void ParseRequested_RecognizesDutchArrivalAfterTheTime()
    {
        var (window, ambiguous) = TimeWindow.ParseRequested("Koop een dagticket om 08:00 aan te komen.");

        Assert.False(ambiguous);
        Assert.Equal(new TimeWindow(ArriveAfter: "08:00", ArriveBefore: "08:00"), window);
    }

    [Theory]
    [InlineData("Koop een dagticket om 08:00.", true, null)]
    [InlineData("Koop een dagticket om 08:00 te vertrekken.", false, "08:00")]
    public void ParseRequested_RequiresClarificationForBareExactTimes(string input, bool ambiguous, string? departTime)
    {
        var (window, actualAmbiguous) = TimeWindow.ParseRequested(input);

        Assert.Equal(ambiguous, actualAmbiguous);
        if (departTime is null)
            Assert.Null(window);
        else
            Assert.Equal(new TimeWindow(DepartAfter: departTime, DepartBefore: departTime), window);
    }
}
