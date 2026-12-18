namespace AeroNext.Core.Fleet;

/// <summary>
/// The production backlog: orders not yet delivered, oldest first once
/// sorted for resolution. Immutable — AircraftOrderResolver produces a new
/// board rather than mutating this one.
/// </summary>
public sealed record AircraftOrderBoard(IReadOnlyList<PendingAircraftOrder> Queue)
{
    public static AircraftOrderBoard Empty { get; } = new(Array.Empty<PendingAircraftOrder>());

    /// <summary>
    /// How many aircraft of each type one airline still has on order (not
    /// yet delivered), keyed by type id - what that airline knows of its
    /// own orders. Types with nothing on order are absent.
    /// </summary>
    public IReadOnlyDictionary<string, int> OnOrderByTypeId(string airlineName) =>
        Queue.Where(p => p.Airline.Name == airlineName)
            .GroupBy(p => p.Type.Id, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(p => p.Quantity), StringComparer.Ordinal);
}
