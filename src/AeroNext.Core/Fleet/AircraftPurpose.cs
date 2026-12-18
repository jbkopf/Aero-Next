using AeroNext.Core.World;

namespace AeroNext.Core.Fleet;

/// <summary>What an aircraft was acquired to do.</summary>
public enum AircraftPurposeKind
{
    /// <summary>Open a pair the airline doesn't serve yet.</summary>
    NewRoute,

    /// <summary>Add another aircraft to a route the airline already flies.</summary>
    GrowRoute,

    /// <summary>Replace a route's aircraft type with this one.</summary>
    TypeSwap,
}

/// <summary>
/// Why an aircraft was bought or leased - the route it was ordered for and
/// what it was meant to do there (docs/ROUTE_AIRCRAFT_ADJUSTMENT_DESIGN.md,
/// "Order reasons"). Optional on AircraftOrder and LeaseAircraftOrder; it
/// travels with the order through the production line or the lease pool
/// onto each delivered FleetUnit, and is cleared once that unit is put on
/// a route. When the engine picks idle aircraft for a route it takes ones
/// ordered for that route first and ones ordered for another route last,
/// so a reason holds an aircraft for its route without ever blocking its
/// use elsewhere.
///
/// Route identity is the unordered pair (PairKey): a route opened from
/// either end, or flown through different stops, is the same route.
/// </summary>
public sealed record AircraftPurpose(AircraftPurposeKind Kind, City Origin, City Destination)
{
    /// <summary>The route as an unordered pair of city ids, the same shape as QuarterEngine.NormalizedPairKey.</summary>
    public (string, string) PairKey => string.CompareOrdinal(Origin.Id, Destination.Id) <= 0
        ? (Origin.Id, Destination.Id)
        : (Destination.Id, Origin.Id);

    /// <summary>The same reason for the same route, whichever way round its endpoints were given.</summary>
    public bool IsSameAs(AircraftPurpose other) => Kind == other.Kind && PairKey == other.PairKey;
}
