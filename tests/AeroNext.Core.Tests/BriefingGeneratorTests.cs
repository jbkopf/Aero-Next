using AeroNext.Core;
using AeroNext.Core.Airlines;
using AeroNext.Core.Turns;
using AeroNext.Core.World;
using Xunit;

namespace AeroNext.Core.Tests;

public class BriefingGeneratorTests
{
    private static City MakeCity(string id, double lat, double lon, int weight) =>
        new(id, id.ToUpperInvariant(), Region.EastAsia, lat, lon, weight, false, null);

    private static readonly GravityDemandModel DemandModel = new();
    private static readonly AircraftType Aircraft = new("t", "Test", Seats: 100);

    [Fact]
    public void Generate_FirstQuarter_ReportsEveryRouteAsEntered()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };
        var current = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(null, current);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.RouteEntered);
    }

    [Fact]
    public void Generate_UnchangedNetwork_ProducesNoItems()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, Array.Empty<QuarterOrder>(), cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.Empty(briefing);
    }

    [Fact]
    public void Generate_NewRouteAddedLaterQuarter_IsReportedAsEntered()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var c = MakeCity("c", 2, 2, 50);
        var cities = new[] { a, b, c };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new RouteOrder(a, c, Aircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        var entered = Assert.Single(briefing);
        Assert.Equal(ExceptionKind.RouteEntered, entered.Kind);
        Assert.Contains("a-c", entered.Message);
    }

    private static readonly AircraftType SmallAircraft = new("small", "Small", Seats: 2);
    private static readonly AircraftType BigAircraft = new("big", "Big", Seats: 300);

    [Fact]
    public void Generate_LoadFactorDrop_AboveThreshold_IsReported()
    {
        // Same fixed demand both quarters; capacity swings from saturated
        // to nowhere-near-saturated by swapping to a much bigger aircraft
        // (M32: WeeklyRoundTrips is derived now, not a hand-picked number,
        // so a capacity swing this large comes from aircraft size, not
        // frequency). Permissive mode (no fleet passed) allows the type
        // change on an already-served pair between quarters.
        var a = MakeCity("a", 0, 0, 4);
        var b = MakeCity("b", 1, 1, 4);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, SmallAircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new RouteOrder(a, b, BigAircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.LoadFactorDropped);
    }

    [Fact]
    public void Generate_LoadFactorSurge_AboveThreshold_IsReported()
    {
        // Mirror image of the drop test: same fixed demand, a much smaller
        // aircraft swapped in instead, so load factor rises sharply.
        var a = MakeCity("a", 0, 0, 4);
        var b = MakeCity("b", 1, 1, 4);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, BigAircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new RouteOrder(a, b, SmallAircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.LoadFactorSurged);
    }

    [Fact]
    public void Generate_CapsAtFiveItems()
    {
        var cities = Enumerable.Range(0, 14).Select(i => MakeCity($"c{i}", i, i, 50)).ToList();
        var hub = cities[0];

        // 13 spokes off one hub, all entering in the same quarter — a high
        // action cap so every order is applied, isolating the briefing's
        // own 5-item cap from budget-driven rejections (covered separately
        // in QuarterEngineTests).
        var orders = cities.Skip(1).Select(spoke => (QuarterOrder)new RouteOrder(hub, spoke, Aircraft)).ToArray();
        var quarter = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), currentActionCap: 20, orders, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(null, quarter);

        Assert.Equal(5, briefing.Count);
    }

    [Fact]
    public void Generate_RejectedOrder_IsReported()
    {
        var cities = Enumerable.Range(0, 5).Select(i => MakeCity($"c{i}", i, i, 50)).ToList();
        var hub = cities[0];
        var orders = cities.Skip(1).Select(spoke => (QuarterOrder)new RouteOrder(hub, spoke, Aircraft)).ToArray();

        var quarter = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, orders, cities, DemandModel);
        var briefing = BriefingGenerator.Generate(null, quarter);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.OrderRejectedOverBudget);
    }

    [Fact]
    public void Generate_RejectedNonRouteOrder_IsReportedAsOverBudget_NotOutOfRange()
    {
        // A contested order (no aircraft, no range concept) rejected purely
        // for budget must never be mistaken for an out-of-range rejection.
        var gateway = new City("gw", "Gateway", Region.EastAsia, 0, 0, 50, true, 1);
        var orders = new QuarterOrder[]
        {
            new NegotiationOrder(gateway, Money.FromDollars(1)),
            new NegotiationOrder(gateway, Money.FromDollars(1)),
            new NegotiationOrder(gateway, Money.FromDollars(1)),
            new NegotiationOrder(gateway, Money.FromDollars(1)), // 4th exceeds the base cap of 3
        };

        var quarter = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, orders, new[] { gateway }, DemandModel);
        var briefing = BriefingGenerator.Generate(null, quarter);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.OrderRejectedOverBudget);
        Assert.DoesNotContain(briefing, i => i.Kind == ExceptionKind.OrderRejectedOutOfRange);
    }

    [Fact]
    public void Generate_ExecutiveHire_IsReported()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };
        var orders = new QuarterOrder[] { new RouteOrder(a, b, Aircraft), new HireExecutiveOrder() };

        var quarter = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, orders, cities, DemandModel);
        var briefing = BriefingGenerator.Generate(null, quarter);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.ActionCapIncreased);
    }

    [Fact]
    public void Generate_AdjustRouteOrderChangesAircraftType_IsReported()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new AdjustRouteOrder(a, b, BigAircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        var changed = Assert.Single(briefing.Where(i => i.Kind == ExceptionKind.RouteAircraftTypeChanged));
        Assert.Contains("a-b", changed.Message);
        Assert.Contains("now 1 aircraft (was 1)", changed.Message);
    }

    [Fact]
    public void Generate_AdjustRouteOrderKeepingSeveralAircraft_ReportsOldAndNewCount()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };
        var grow = new QuarterOrder[] { new RouteOrder(a, b, Aircraft), new RouteOrder(a, b, Aircraft), new RouteOrder(a, b, Aircraft) };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, grow, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new AdjustRouteOrder(a, b, BigAircraft, AircraftCount: 2) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        var changed = Assert.Single(briefing.Where(i => i.Kind == ExceptionKind.RouteAircraftTypeChanged));
        Assert.Contains("now 2 aircraft (was 3)", changed.Message);
    }

    [Fact]
    public void Generate_SameTypeGrowth_DoesNotReportAircraftTypeChanged()
    {
        // Ordinary same-type growth (not a swap) must never be mistaken
        // for a type change, even though AircraftCount itself changes.
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.DoesNotContain(briefing, i => i.Kind == ExceptionKind.RouteAircraftTypeChanged);
    }

    [Fact]
    public void Generate_RejectedAdjustRouteOrder_OutOfRange_IsReported()
    {
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 50, 50, 50); // ~7,800km apart
        var shortRange = new AircraftType("sr", "ShortRange", Seats: 100, RangeKm: 100);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new AdjustRouteOrder(a, b, shortRange) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.OrderRejectedOutOfRange);
    }

    [Fact]
    public void Generate_RejectedAdjustRouteOrder_NotYetAvailable_IsReported()
    {
        // Distinct from the out-of-range test above - this one is
        // in-range but era-gated, so it falls through the earlier range
        // check and exercises DescribeRejection's own AdjustRouteOrder
        // arm of the aircraft-lookup switch.
        var a = MakeCity("a", 0, 0, 50);
        var b = MakeCity("b", 1, 1, 50);
        var futureAircraft = new AircraftType("fa", "Future", Seats: 100, AvailableFromYear: 2050);
        var cities = new[] { a, b };

        var quarter1 = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.BaseActionCap, new[] { new RouteOrder(a, b, Aircraft) }, cities, DemandModel);
        var quarter2 = QuarterEngine.RunQuarter(2, quarter1.Routes, quarter1.ActionCap, new[] { new AdjustRouteOrder(a, b, futureAircraft) }, cities, DemandModel);

        var briefing = BriefingGenerator.Generate(quarter1, quarter2);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.OrderRejectedAircraftNotYetAvailable);
    }

    [Fact]
    public void Generate_RejectedHireExecutiveOrder_AtHeadcountCap_IsReportedAsOverBudget()
    {
        var quarter = QuarterEngine.RunQuarter(1, Array.Empty<Route>(), QuarterEngine.MaxActionCap, new QuarterOrder[] { new HireExecutiveOrder() }, Array.Empty<City>(), DemandModel);

        var briefing = BriefingGenerator.Generate(null, quarter);

        Assert.Contains(briefing, i => i.Kind == ExceptionKind.OrderRejectedOverBudget && i.Message.Contains("hire executive"));
    }
}
