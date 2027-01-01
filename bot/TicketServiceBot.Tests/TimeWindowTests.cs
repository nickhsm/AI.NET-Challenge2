using TicketServiceBot.Core.Conversation;

namespace TicketServiceBot.Tests;

public class TimeWindowTests
{
    [Fact]
    public void ParseRequested_RecognizesDutchArrivalAfterTheTime()
    {
        var (window, ambiguous, invalid) = TimeWindow.ParseRequested("Koop een dagticket om 08:00 aan te komen.");

        Assert.False(ambiguous);
        Assert.False(invalid);
        Assert.Equal(new TimeWindow(ArriveAfter: "08:00", ArriveBefore: "08:00"), window);
    }

    [Theory]
    [InlineData("voor 08:00 aankomen", "07:59:59", false)]
    [InlineData("uiterlijk 08:00 aankomen", "08:00", false)]
    [InlineData("voor 00:00 aankomen", null, true)]
    [InlineData("voor 24:00 aankomen", "23:59:59", false)]
    public void ParseRequested_UsesSecondPrecisionForArrivalCutoffs(string wording, string? upper, bool invalid)
    {
        var (window, ambiguous, actualInvalid) = TimeWindow.ParseRequested($"Koop een dagticket {wording}.");

        Assert.False(ambiguous);
        Assert.Equal(invalid, actualInvalid);
        if (!invalid)
            Assert.Equal(upper, window?.ArriveBefore);
    }

    [Theory]
    [InlineData("Koop een dagticket na 9 uur.", "09:00", null)]
    [InlineData("Koop een dagticket tussen 09:00 en 10:00.", "09:00", "10:00")]
    [InlineData("Buy a day ticket between 09:00 and 10:00.", "09:00", "10:00")]
    public void ParseRequested_RecognizesDepartureBounds(string input, string departAfter, string? departBefore)
    {
        var (window, ambiguous, invalid) = TimeWindow.ParseRequested(input);

        Assert.False(ambiguous);
        Assert.False(invalid);
        Assert.Equal(new TimeWindow(DepartAfter: departAfter, DepartBefore: departBefore), window);
    }

    [Fact]
    public void ParseRequested_DoesNotAssumeDepartureForAnUnqualifiedBoundAfterAnArrivalBound()
    {
        var (_, ambiguous, invalid) = TimeWindow.ParseRequested("Buy a day ticket arriving after 09:00 and before 10:00.");

        Assert.True(ambiguous);
        Assert.False(invalid);
    }

    [Theory]
    [InlineData("Koop een dagticket om 08:00.", true, null)]
    [InlineData("Koop een dagticket om 08:00 te vertrekken.", false, "08:00")]
    public void ParseRequested_RequiresClarificationForBareExactTimes(string input, bool ambiguous, string? departTime)
    {
        var (window, actualAmbiguous, actualInvalid) = TimeWindow.ParseRequested(input);

        Assert.Equal(ambiguous, actualAmbiguous);
        Assert.False(actualInvalid);
        if (departTime is null)
            Assert.Null(window);
        else
            Assert.Equal(new TimeWindow(DepartAfter: departTime, DepartBefore: departTime), window);
    }

    [Fact]
    public void ParseRequested_PreservesExactTimeSeconds()
    {
        var (window, ambiguous, invalid) = TimeWindow.ParseRequested(
            "Koop een dagticket om 09:00:30 te vertrekken.");

        Assert.False(ambiguous);
        Assert.False(invalid);
        Assert.Equal(new TimeWindow(DepartAfter: "09:00:30", DepartBefore: "09:00:30"), window);
    }

    [Fact]
    public void IsWithin_RejectsAnExactDepartureAtTheExclusiveCutoff()
    {
        var (cutoff, _, _) = TimeWindow.ParseRequested("Buy a day ticket before 08:00.");
        var atCutoff = new TimeWindow(DepartAfter: "08:00", DepartBefore: "08:00:00");
        var beforeCutoff = new TimeWindow(DepartAfter: "07:59:59", DepartBefore: "07:59:59");

        Assert.NotNull(cutoff);
        Assert.False(atCutoff.IsWithin(cutoff));
        Assert.True(beforeCutoff.IsWithin(cutoff));
        Assert.True(atCutoff.IsWithin(atCutoff));
    }

    [Fact]
    public void ParseRequested_FlagsInvalidStatedTime()
    {
        var (window, ambiguous, invalid) = TimeWindow.ParseRequested("Koop een dagticket na 09:90.");

        Assert.False(ambiguous);
        Assert.True(invalid);
        Assert.Null(window);
    }
}
