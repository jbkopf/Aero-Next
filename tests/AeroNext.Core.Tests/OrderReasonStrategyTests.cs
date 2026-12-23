using AeroNext.Core.Ai;
using AeroNext.Core.Airlines;
using AeroNext.Core.Fleet;
using AeroNext.Core.Turns;
using AeroNext.Core.World;
using Xunit;

namespace AeroNext.Core.Tests;

/// <summary>
/// Order reasons (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md): every strategy
/// sends aircraft that arrived for a reason to it before anything else, each
/// within its own limits. AiToolkitTests covers the step itself.
/// </summary>
public class OrderReasonStrategyTests
{
    private static City MakeCity(string id, Region region, double lat, double lon, int weight) =>
        new(id, id.ToUpperInvariant(), region, lat, lon, weight, false, null, null);

    private static readonly City Home = MakeCity("ha", Region.NorthAmerica, 0, 0, 100);
    private static readonly City Busy = MakeCity("hb", Region.NorthAmerica, 3, 3, 100);
    private static readonly City Open = MakeCity("hc", Region.NorthAmerica, 3, -3, 100);
    private static readonly City Abroad = MakeCity("ab", Region.Europe, 3, 6, 100);
    private static readonly AircraftType Aircraft = new("t", "Test", Seats: 100, RangeKm: 10_000, CruiseSpeedKmh: 900, CostPerAvailableSeatKm: 0.1);
    private static readonly AircraftType Bigger = Aircraft with { Id = "bigger", Seats = 200 };

    private static StrategyContext Context(AirlineFleet fleet) =>
        new(new[] { new Route(Home, Busy, Aircraft, AircraftCount: 2) }, ActionCap: 3, new[] { Home, Busy, Open, Abroad }, new GravityDemandModel(),
            new[] { Aircraft, Bigger }, fleet, Home.Region, Home);

    private static AirlineFleet Arrived(AirlineFleet fleet, AircraftType type, AircraftPurposeKind kind, City origin, City destination) =>
        FleetLedger.ApplyDelivery(fleet, type, 1, FleetOwnershipMode.Owned, new AircraftPurpose(kind, origin, destination));

    public static TheoryData<IAiStrategy> GrowthStrategies => new()
    {
        new BalancedGrowthStrategy(),
        new NetworkOptimizerStrategy(),
        new DomesticProfitOptimizerStrategy(),
        new RapidExpansionStrategy(),
    };

    [Theory]
    [MemberData(nameof(GrowthStrategies))]
    public void GrowthStrategy_OpensTheRouteAnAircraftArrivedFor(IAiStrategy strategy)
    {
        var context = Context(Arrived(AirlineFleet.Empty, Aircraft, AircraftPurposeKind.NewRoute, Open, Home));

        var orders = strategy.DecideOrders(context);

        Assert.Contains(orders.OfType<RouteOrder>(), o => o.Origin == Home && o.Destination == Open);
    }

    [Theory]
    [InlineData(typeof(NetworkOptimizerStrategy))]
    [InlineData(typeof(DomesticProfitOptimizerStrategy))]
    public void HomeRegionStrategy_NeverOpensAbroadForAReason(Type strategyType)
    {
        var strategy = (IAiStrategy)Activator.CreateInstance(strategyType)!;
        var context = Context(Arrived(AirlineFleet.Empty, Aircraft, AircraftPurposeKind.NewRoute, Home, Abroad));

        var orders = strategy.DecideOrders(context);

        Assert.DoesNotContain(orders.OfType<RouteOrder>(), o => o.Destination == Abroad || o.Origin == Abroad);
    }

    [Fact]
    public void Distress_StillMakesTheSwapItsAircraftArrivedFor_ButOpensNothing()
    {
        var fleet = Arrived(AirlineFleet.Empty, Aircraft, AircraftPurposeKind.NewRoute, Home, Open);
        fleet = Arrived(fleet, Bigger, AircraftPurposeKind.TypeSwap, Home, Busy);

        var orders = DistressStrategy.Instance.DecideOrders(Context(fleet));

        var swap = Assert.IsType<AdjustRouteOrder>(Assert.Single(orders.Where(o => o is AdjustRouteOrder or RouteOrder)));
        Assert.Equal((Busy.Id, Bigger.Id), (swap.Destination.Id, swap.AircraftType.Id));
    }
}
