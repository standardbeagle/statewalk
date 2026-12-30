using System.Text.Json.Nodes;
using Statewalk.Driver;

namespace Queues.Drivers;

/// <summary>The items of samples/queues/item.kdl, and where one is, as the queue and the parties around it show it.</summary>
static class Items
{
    /// <summary>What each producer puts, in this order.</summary>
    public static readonly IReadOnlyDictionary<string, Item[]> Of = new Dictionary<string, Item[]> { ["a"] = [new("a", 1), new("a", 2)], ["b"] = [new("b", 1)] };

    public static Item Named(string name) => Of.Values.SelectMany(i => i).Single(i => i.ToString() == name);

    /// <param name="name">The item, as the model names it.</param>
    /// <param name="queue">What the queue holds.</param>
    /// <param name="put">The items whose put has returned.</param>
    /// <param name="consumed">The items their consumers have for good, one entry for each time.</param>
    public static Reply Look(string name, QueueView queue, IReadOnlyCollection<Item> put, IReadOnlyCollection<Item> consumed)
    {
        var item = Named(name);
        var line = queue.Waiting.ToList();
        var place = consumed.Contains(item) ? "consumed"
            : queue.OnTheirWay.Contains(item) ? "onItsWay"
            : line.Contains(item) ? "waiting"
            : put.Contains(item) ? "lost"
            : "unmade";
        return DriverHost.Ok() with
        {
            Fields = new() { ["place"] = place, ["times"] = consumed.Count(c => c == item), ["ahead"] = place == "waiting" ? line.IndexOf(item) : 0 },
        };
    }
}
