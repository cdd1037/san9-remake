using System.Collections.Immutable;
using San9.Core.Domain;

namespace San9.Application.AI.Planning;

// One directed promise belongs to the force. Only the current control pass
// needs the failed sources. Later turns rebuild the contribution from orders.
internal sealed record RequestAllocation(AttackRequestState Request)
{
    internal ImmutableHashSet<int> Sources { get; init; } = [];
    internal bool Accepted { get; init; }
    internal bool Closed => Accepted || Sources.Count >= 2;

    internal RequestAllocation After(int home, bool accepted) =>
        this with { Sources = Sources.Add(home), Accepted = accepted };
}
