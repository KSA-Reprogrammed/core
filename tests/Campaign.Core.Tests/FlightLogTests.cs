using Campaign.Core;
using static Campaign.Core.Tests.Fixtures;

namespace Campaign.Core.Tests;

/// <summary>FlightLog: the records of a flight and a trace that stays small however long it lasts.</summary>
public class FlightLogTests
{
    [Fact]
    public void KeepsTheRecordsOfAHop()
    {
        var log = new FlightLog("Hopper", 100);
        log.Add(100, Landed(), 0);
        log.Add(110, Flying(5_000), 300);
        log.Add(120, Flying(12_000), 450);
        log.Add(130, Flying(4_000), 200);
        log.Add(140, Landed(), 0);

        Assert.Equal(12_000, log.ApexMeters);
        Assert.Equal(120, log.ApexSeconds);
        Assert.Equal(450, log.TopSpeed);
        Assert.Equal(40, log.DurationSeconds);
        Assert.Equal(1, log.Touchdowns);
        Assert.Equal([KerbinFacts.Id], log.Bodies);
        Assert.Equal(5, log.Trace().Count);
    }

    [Fact]
    public void StandingOnThePadIsNotATouchdown()
    {
        var log = new FlightLog("Pad", 0);
        log.Add(0, Landed(), 0);
        log.Add(1, Landed(), 0);
        Assert.Equal(0, log.Touchdowns);
    }

    [Fact]
    public void MeasuresTheTrackOverTheGround()
    {
        var log = new FlightLog("Polar", 0);
        log.Add(0, Flying(1_000, latitude: 0), 100);
        log.Add(10, Flying(1_000, latitude: 90), 100);
        Assert.Equal(Math.PI / 2 * KerbinFacts.RadiusMeters, log.GroundMeters, 3);
    }

    [Fact]
    public void ALongFlightStaysWithinTheTraceAndKeepsItsEnds()
    {
        var log = new FlightLog("Long", 0);
        for (int i = 0; i <= 100_000; i++) log.Add(i, Flying(i), 1);

        var trace = log.Trace();
        Assert.InRange(trace.Count, FlightLog.MaxPoints / 2, FlightLog.MaxPoints + 1);
        Assert.Equal(0, trace[0].Seconds);
        Assert.Equal(100_000, trace[^1].Seconds);
        Assert.Equal(100_000, log.ApexMeters);
        for (int i = 1; i < trace.Count; i++) Assert.True(trace[i].Seconds > trace[i - 1].Seconds);
    }

    [Fact]
    public void IgnoresTimeGoingBackAndBrokenNumbers()
    {
        var log = new FlightLog("Odd", 50);
        log.Add(60, Flying(1_000), 10);
        log.Add(55, Flying(9_000), 10);
        log.Add(70, Flying(double.NaN), 10);
        Assert.Equal(1_000, log.ApexMeters);
        Assert.Equal(60, log.EndSeconds);
    }
}
