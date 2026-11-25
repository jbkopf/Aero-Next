using AeroNext.Core.Fleet;

namespace AeroNext.Core.Airlines;

/// <summary>
/// Read-only query surface for a future UI's route-management menu — not
/// itself a QuarterEngine input, just answers "what can this menu offer
/// the player right now for this route." See
/// docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md for the full design.
/// </summary>
public static class RouteAdjustmentOptions
{
    /// <summary>
    /// Every type eligible for an AdjustRouteOrder on this route: the
    /// airline holds at least 1 idle unit of it, it can physically reach
    /// this route's distance, and it isn't the route's own current type
    /// (AdjustRouteOrder itself would reject that — see its own doc
    /// comment). How many aircraft of a chosen type the swap can keep is
    /// MaxSwapCount's question.
    ///
    /// Range is checked against the route's current stops, leg by leg
    /// (docs/MULTI_STOP_ROUTES_DESIGN.md) - a type that could only fly the
    /// route with a different stop list isn't offered here.
    /// </summary>
    public static IReadOnlyList<AircraftType> EligibleTypesForSwap(Route route, AirlineFleet fleet) =>
        fleet.Idle
            .Select(u => u.Type)
            .Distinct()
            .Where(type => type.Id != route.Aircraft.Id && RoutePath.IsWithinRange(route.Origin, route.Stops, route.Destination, type))
            .OrderBy(type => type.Id, StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// The largest AircraftCount an AdjustRouteOrder to
    /// <paramref name="type"/> can ask for on this route: the lower of the
    /// aircraft the route flies now and the idle units of that type on
    /// hand. 0 when the type isn't eligible at all (see
    /// EligibleTypesForSwap) - the menu offers 1 through this number.
    /// </summary>
    public static int MaxSwapCount(Route route, AirlineFleet fleet, AircraftType type) =>
        EligibleTypesForSwap(route, fleet).Any(t => t.Id == type.Id)
            ? Math.Min(route.AircraftCount, fleet.Idle.Count(u => u.Type.Id == type.Id))
            : 0;
}
