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
var bug = Environment.GetEnvironmentVariable("ORDER_BUG");
return await DriverHost.RunAsync(new OrderDriver(service => args.FirstOrDefault() switch
{
    "api" => new ApiLevel(service, new OrderApi(service, bug)),
    "ui" => new UiLevel(new OrderPage(new OrderApi(service, bug), bug)),
    _ => new ClassesLevel(service),
}, bug));

/// <summary>The "product": a store of orders with its own rules, written separately from the model.</summary>
sealed class OrderService(string? bug)
{
    private readonly Dictionary<int, (string Status, string Owner)> _orders = new();
    private int _next;

    /// <summary>Makes an order, or returns the refusal code.</summary>
    public (int Id, string? Code) Draft(string customer, string role)
    {
        if (role != "customer") return (0, "forbidden");
        _orders[++_next] = ("draft", customer);
        return (_next, null);
    }

    public string? Status(int id) => _orders.TryGetValue(id, out var o) ? o.Status : null;

    /// <summary>Changes an order's status, or returns the refusal code.</summary>
    public string? Change(int id, string verb, string role)
    {
        if (!_orders.TryGetValue(id, out var o)) return "not_found";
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
        _orders[id] = (next, o.Owner);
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
    public string? Shown(int id) => api.Get(id) is "approved" && bug == "stale-page" ? "submitted" : api.Get(id);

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
    public string? Press(int id, string button, string role) => api.Post($"/orders/{id}/{button}", role).Code is { } code ? $"This order cannot be changed that way ({code})." : null;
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

sealed class OrderDriver(Func<OrderService, ILevel> levelOf, string? bug) : IDriverHandler
{
    private ILevel _level = levelOf(new OrderService(bug));
    private readonly Dictionary<string, int> _ids = new();

    public Reply Hello(Request request) => new() { Result = "ok", Driver = _level.Name, Adapters = ["memory"] };

    public Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        _level = levelOf(new OrderService(bug));
        _ids.Clear();
        return Task.FromResult(DriverHost.Ok());
    }

    public Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        if (r.Action == "draft")
        {
            var (made, reply) = _level.Draft(r.Actor!, r.Role!);
            if (made != 0) _ids[r.Instance!] = made;
            return Task.FromResult(reply);
        }
        return Task.FromResult(_ids.TryGetValue(r.Instance!, out var id)
            ? _level.Do(id, r.Action!, r.Role!)
            : DriverHost.Unsupported($"{r.Instance} was never drafted, so it has no id"));
    }

    // An order nobody drafted has no id yet; none has the id 0.
    public Task<Reply> ObserveAsync(Request r, CancellationToken ct) => Task.FromResult(_level.Look(_ids.GetValueOrDefault(r.Instance!)));

    public Task ShutdownAsync() => Task.CompletedTask;
}
