using System.Text.Json;
using System.Text.Json.Nodes;
using Statewalk.Driver;

// A sample driver: binds the order model to a toy in-memory order service. A real driver calls a
// product through its classes, API or UI; this one shows the shape.
//
// It is the driver of each level the model names (samples/order/binders.kdl): `classes`, the default, calls the service itself; `api`
// goes through the routes in front of it; `ui` reads a page and presses its buttons, and the page calls the routes.
//
// ORDER_BUG puts a fault into one level. As each is built on the one below, the lowest level that fails is where the fault is:
//   cancel-submitted   classes: the service cancels a submitted order, which the model forbids
//   no-revise-route    api: a route is left out
//   stale-view         api: a submitted order is shown as a draft. The api level also reads the service, as the probe of an observe, and
//                      the finding beside the failure says that the order inside is right
//   stale-page         ui: the page goes on showing an approved order as submitted
//   unsaved-submit     ui: the page shows an order as submitted and never sends it. Only who reads the order elsewhere can tell
//
// ORDER_PAGE_MS makes every use of the page take that many milliseconds, as a browser's do: this one is a few objects in memory.
var bug = Environment.GetEnvironmentVariable("ORDER_BUG");
var pageTime = args.FirstOrDefault() == "ui" && int.TryParse(Environment.GetEnvironmentVariable("ORDER_PAGE_MS"), out var ms) ? ms : 0;
return await DriverHost.RunAsync(new OrderDriver(service => args.FirstOrDefault() switch
{
    "api" => new ApiLevel(service, new OrderApi(service, bug)),
    "ui" => new UiLevel(new OrderPage(new OrderApi(service, bug), bug)),
    _ => new ClassesLevel(service),
}, bug, pageTime));

/// <summary>
/// Where the orders are. The api and the ui are processes of their own, so the "database" is a file, and a session says which. A driver that
/// was given no session makes its own.
/// </summary>
sealed class OrderStore(string? path)
{
    public sealed record Order(string Status, string Owner);

    private Dictionary<int, Order> _orders = new();

    public string? Path => path;

    public Dictionary<int, Order> Orders => _orders = path != null && File.Exists(path) ? JsonSerializer.Deserialize<Dictionary<int, Order>>(File.ReadAllText(path))! : _orders;

    public void Put(int id, Order order)
    {
        _orders = Orders;
        _orders[id] = order;
        if (path != null) File.WriteAllText(path, JsonSerializer.Serialize(_orders));
    }
}

/// <summary>The "product": a store of orders with its own rules, written separately from the model.</summary>
sealed class OrderService(string? bug, OrderStore store)
{
    public OrderStore Store => store;

    /// <summary>Makes an order, or returns the refusal code.</summary>
    public (int Id, string? Code) Draft(string customer, string role)
    {
        if (role != "customer") return (0, "forbidden");
        var id = store.Orders.Keys.DefaultIfEmpty().Max() + 1;
        store.Put(id, new("draft", customer));
        return (id, null);
    }

    public string? Status(int id) => store.Orders.GetValueOrDefault(id)?.Status;

    /// <summary>Changes an order's status, or returns the refusal code.</summary>
    public string? Change(int id, string verb, string role)
    {
        if (store.Orders.GetValueOrDefault(id) is not { } o) return "not_found";
        string? next = (verb, o.Status, role) switch
        {
            ("submit", "draft", "customer") => "submitted",
            ("approve", "submitted", "manager") => "approved",
            ("reject", "submitted", "manager") => "rejected",
            ("revise", "rejected", "customer") => "draft",
            ("cancel", "draft" or "rejected", "customer") => "cancelled",
            ("cancel", "submitted", "customer") when bug == "cancel-submitted" => "cancelled",
            (_, _, var r) when r != "customer" && verb is "submit" or "revise" or "cancel" => null,
            _ => null,
        };
        if (next == null) return role is "customer" or "manager" ? "invalid_transition" : "forbidden";
        store.Put(id, o with { Status = next });
        return null;
    }
}

/// <summary>The routes in front of the service, as a client meets them: a path in, a status and a code out.</summary>
sealed class OrderApi(OrderService service, string? bug)
{
    public (int Id, string? Code) PostNew(string customer, string role) => service.Draft(customer, role);

    public (int Status, string? Code) Post(string path, string role)
    {
        if (path.Split('/') is not ["", "orders", var id, "submit" or "approve" or "reject" or "revise" or "cancel"] || !int.TryParse(id, out var n)) return (404, "no_route");
        var verb = path.Split('/')[3];
        if (verb == "revise" && bug == "no-revise-route") return (404, "no_route");
        var refusal = service.Change(n, verb, role);
        return refusal == null ? (200, null) : (409, refusal);
    }

    public string? Get(int id) => service.Status(id) is "submitted" && bug == "stale-view" ? "draft" : service.Status(id);
}

/// <summary>The page in front of the routes, as a person meets it: the status it shows, buttons, and a message when something did not work.</summary>
sealed class OrderPage(OrderApi api, string? bug)
{
    private readonly HashSet<int> _unsaved = [];

    public string? Shown(int id) => _unsaved.Contains(id) ? "submitted" : api.Get(id) is "approved" && bug == "stale-page" ? "submitted" : api.Get(id);

    /// <summary>The buttons somebody sees. Cancel stays for as long as an order is not cancelled, so that the message can say why it no longer works.</summary>
    public IReadOnlyList<string> Buttons(int id, string role) => (role, Shown(id)) switch
    {
        ("customer", "draft") => ["submit", "cancel"],
        ("customer", "rejected") => ["revise", "cancel"],
        ("customer", "submitted" or "approved") => ["cancel"],
        ("manager", "submitted") => ["approve", "reject"],
        _ => [],
    };

    /// <summary>The list of orders has a button for a new one, which only customers see.</summary>
    public bool HasNewButton(string role) => role == "customer";

    public int PressNew(string customer, string role) => api.PostNew(customer, role).Id;

    /// <summary>Presses a button. Returns the message the page then shows, or null when it worked.</summary>
    public string? Press(int id, string button, string role) => button == "submit" && bug == "unsaved-submit" && _unsaved.Add(id) ? null
        : api.Post($"/orders/{id}/{button}", role).Code is { } code ? $"This order cannot be changed that way ({code})." : null;
}

/// <summary>What differs between the levels: how a step is done and how an order is looked at.</summary>
interface ILevel
{
    string Name { get; }

    /// <summary>Drafts an order; the id is 0 when there is none.</summary>
    (int Id, Reply Reply) Draft(string customer, string role);
    Reply Do(int id, string verb, string role);
    Reply Look(int id);
}

sealed class ClassesLevel(OrderService service) : ILevel
{
    public string Name => "order-sample";
    public (int Id, Reply Reply) Draft(string customer, string role) => service.Draft(customer, role) is var (id, code) && code != null ? (0, DriverHost.Refused(code)) : (id, DriverHost.Done());
    public Reply Do(int id, string verb, string role) => service.Change(id, verb, role) is { } code ? DriverHost.Refused(code) : DriverHost.Done();
    public Reply Look(int id) => DriverHost.Ok(States.Named(service.Status(id)));
}

sealed class ApiLevel(OrderService service, OrderApi api) : ILevel
{
    public string Name => "order-sample-api";
    public (int Id, Reply Reply) Draft(string customer, string role) => api.PostNew(customer, role) is var (id, code) && code != null ? (0, DriverHost.Refused(code)) : (id, DriverHost.Done());
    public Reply Do(int id, string verb, string role) => api.Post($"/orders/{id}/{verb}", role).Code is { } code ? DriverHost.Refused(code) : DriverHost.Done();
    public Reply Look(int id) => DriverHost.Ok(States.Named(api.Get(id))) with { Probe = new InsideReading(States.Named(service.Status(id))) };
}

sealed class UiLevel(OrderPage page) : ILevel
{
    public string Name => "order-sample-ui";

    public (int Id, Reply Reply) Draft(string customer, string role) =>
        page.HasNewButton(role) ? (page.PressNew(customer, role), DriverHost.Done()) : (0, DriverHost.Unsupported($"the page shows a {role} no button for a new order"));

    public Reply Do(int id, string verb, string role) =>
        !page.Buttons(id, role).Contains(verb) ? DriverHost.Unsupported($"the page shows a {role} no {verb} button on this order")
        : page.Press(id, verb, role) is { } message ? DriverHost.RefusedUncoded("message", message) : DriverHost.Done();

    public Reply Look(int id) => DriverHost.Ok(States.Named(page.Shown(id)));
}

static class States
{
    public static string Named(string? status) => status switch
    {
        null => "None",
        "draft" => "Draft",
        "submitted" => "Submitted",
        "approved" => "Approved",
        "rejected" => "Rejected",
        "cancelled" => "Cancelled",
        _ => status,
    };
}

sealed class OrderDriver(Func<OrderService, ILevel> levelOf, string? bug, int pageTime) : IDriverHandler
{
    /// <summary>The version of the store's format; a real driver names its last migration.</summary>
    private const string DataFormat = "orders-1";

    private readonly string _own = Path.Combine(Path.GetTempPath(), $"order-sample-{Environment.ProcessId}.json");
    private OrderStore _store = new(null);
    private ILevel _level = levelOf(new OrderService(bug, new(null)));
    private readonly Dictionary<string, int> _ids = new();

    public Reply Hello(Request request) => new() { Result = "ok", Driver = _level.Name, Adapters = ["memory"], Capabilities = _level is ApiLevel ? ["checkpoint"] : null, DataFormat = _level is ApiLevel ? DataFormat : null };

    public Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        File.Delete(_own);
        _store = new(_level is ClassesLevel ? null : request.Given?["cara.session"].GetValue<string>() ?? _own);
        _level = levelOf(new OrderService(bug, _store));
        _ids.Clear();
        return Task.FromResult(_store.Path is not { } session ? DriverHost.Ok() : DriverHost.Ok() with { Gives = new() { ["cara.session"] = session, ["max.session"] = session } });
    }

    public Task<Reply> SaveAsync(Request request, CancellationToken ct) =>
        Task.FromResult(DriverHost.Ok() with { Checkpoint = JsonSerializer.SerializeToNode(_store.Orders) });

    public Task<Reply> RestoreAsync(Request request, CancellationToken ct)
    {
        foreach (var (id, order) in request.Checkpoint.Deserialize<Dictionary<int, OrderStore.Order>>()!) _store.Put(id, order);
        return Task.FromResult(DriverHost.Ok());
    }

    /// <summary>The order's id: as another level gave it, or as this one made it. An order nobody drafted has none.</summary>
    private int? IdOf(Request r) => r.Given?.GetValueOrDefault("self.id")?.GetValue<int>() ?? (_ids.TryGetValue(r.Instance!, out var id) ? id : null);

    public async Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        await Task.Delay(pageTime, ct);
        if (r.Action == "draft")
        {
            var (made, reply) = _level.Draft(r.Actor!, r.Role!);
            if (made == 0) return reply;
            _ids[r.Instance!] = made;
            return reply with { Gives = new() { ["self.id"] = made } };
        }
        return IdOf(r) is { } id
            ? _level.Do(id, r.Action!, r.Role!)
            : DriverHost.Unsupported($"{r.Instance} was never drafted, so it has no id");
    }

    // An order nobody drafted has no id yet; none has the id 0.
    public async Task<Reply> ObserveAsync(Request r, CancellationToken ct)
    {
        await Task.Delay(pageTime, ct);
        return _level.Look(IdOf(r) ?? 0);
    }

    public Task ShutdownAsync()
    {
        File.Delete(_own);
        return Task.CompletedTask;
    }
}
