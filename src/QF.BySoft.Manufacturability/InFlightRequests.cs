using System;
using System.Collections.Concurrent;

namespace QF.BySoft.Manufacturability;

/// <summary>
///     The parts that are being checked now. Two checks of one part at the same time would import it twice
/// </summary>
public class InFlightRequests
{
    private readonly ConcurrentDictionary<(Guid ProjectId, Guid PartTypeId), byte> _parts = new();

    public bool TryEnter(Guid projectId, Guid partTypeId) => _parts.TryAdd((projectId, partTypeId), 0);

    public void Exit(Guid projectId, Guid partTypeId) => _parts.TryRemove((projectId, partTypeId), out _);
}
