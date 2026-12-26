using Statewalk.Model;

namespace Statewalk.Engine;

/// <summary>
/// Whether the model decides how a step ends, whatever order its followers are taken in. One for a whole exploration:
/// it remembers where each world in between ends, and looks at no more of them than the exploration may.
/// </summary>
internal sealed class FollowOrders(Model.Model model, int limit)
{
    private sealed class Open((World World, DataValues? Data) at, IEnumerable<Step> next)
    {
        public (World World, DataValues? Data) At { get; } = at;
        public Queue<Step> Next { get; } = new(next);
        public (World, DataValues?)? End { get; private set; }

        /// <summary>False when an earlier order ended elsewhere.</summary>
        public bool EndsIn((World, DataValues?) end)
        {
            End ??= end;
            return End.Value.Equals(end);
        }
    }

    private readonly Dictionary<(World, DataValues?), (string? Kind, (World, DataValues?) End)> _known = [];

    /// <summary>The limit was reached, so an order may have been left out.</summary>
    public bool Truncated { get; private set; }

    /// <summary>
    /// Why the model does not decide what follows from the world an action left: it goes on for ever (<see cref="Semantics.Endless"/>),
    /// or another order ends elsewhere (<see cref="Semantics.Ambiguous"/>). Null when it does. Without <paramref name="data"/>, an
    /// order matters only when it ends in another world.
    /// </summary>
    public string? Undecided(World after, DataValues? data)
    {
        if (_known.TryGetValue((after, data), out var before)) return before.Kind;
        // Nearly every world is one that nothing follows: it is no order to look at, and is not counted as one.
        var first = Semantics.Following(model, after).ToList();
        if (first.Count == 0) return null;
        var open = new Stack<Open>();
        var path = new HashSet<World>();
        void Enter((World World, DataValues? Data) at, List<Step> next)
        {
            path.Add(at.World);
            open.Push(new Open(at, next));
        }
        // What is true of a world is true of every world that leads to it.
        string Found(string kind)
        {
            foreach (var o in open) _known[o.At] = (kind, o.At);
            return kind;
        }
        Enter((after, data), first);
        while (true)
        {
            var o = open.Peek();
            if (o.Next.TryDequeue(out var s))
            {
                var to = (World: Semantics.Move(model, o.At.World, s.Action, s.Instance),
                    Data: o.At.Data == null ? null : DataSemantics.Move(model, o.At.World, o.At.Data, s.Action, s.Instance, null, null));
                // Guards read no data, so a chain is endless as soon as a world comes back, whatever its data.
                if (path.Contains(to.World)) return Found(Semantics.Endless);
                if (_known.TryGetValue(to, out var known))
                {
                    if (known.Kind != null) return Found(known.Kind);
                    if (!o.EndsIn(known.End)) return Found(Semantics.Ambiguous);
                }
                else if (Semantics.Following(model, to.World).ToList() is var next && next.Count == 0)
                {
                    if (!o.EndsIn(to)) return Found(Semantics.Ambiguous);
                }
                else if (_known.Count + open.Count >= limit)
                {
                    Truncated = true;
                    return null;
                }
                else Enter(to, next);
                continue;
            }
            open.Pop();
            path.Remove(o.At.World);
            var end = o.End ?? o.At;
            _known[o.At] = (null, end);
            if (open.Count == 0) return null;
            if (!open.Peek().EndsIn(end)) return Found(Semantics.Ambiguous);
        }
    }
}
