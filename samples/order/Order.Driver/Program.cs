using Statewalk.Driver;

// A sample driver: binds the order model to a toy in-memory order service. A real driver calls a
// product through its API or UI; this one shows the shape. ORDER_BUG=cancel-submitted makes the service
// accept cancelling a submitted order, which the model forbids, to show a failure report.
//
// It serves two binders (samples/order/binders.kdl): `domain`, the default, calls the service itself; `api` goes through the
// routes in front of it. ORDER_BUG=no-revise-route leaves a route out: nothing the domain can show, and the api's wiring does.
//
// The api binder also reads the service itself, as the probe of an observe. ORDER_BUG=stale-view makes the api show a submitted
// order as a draft: the run fails, and the finding beside it says that the order inside is right.
return await DriverHost.RunAsync(new OrderDriver(args is ["api"], Environment.GetEnvironmentVariable("ORDER_BUG")));

/// <summary>The "product": a store of orders with its own rules, written separately from the model.</summary>
sealed class OrderService(string? bug)
{
    private readonly Dictionary<int, (string Status, string Owner)> _orders = new();
    private int _next;

    public int Draft(string customer)
    {
        _orders[++_next] = ("draft", customer);
        return _next;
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

sealed class OrderDriver(bool api, string? bug) : IDriverHandler
{
    private OrderService _service = new(bug);
    private readonly Dictionary<string, int> _ids = new();

    public Reply Hello(Request request) => new() { Result = "ok", Driver = api ? "order-sample-api" : "order-sample", Adapters = ["memory"] };

    public Task<Reply> ResetAsync(Request request, CancellationToken ct)
    {
        _service = new OrderService(bug);
        _ids.Clear();
        return Task.FromResult(DriverHost.Ok());
    }

    public Task<Reply> PerformAsync(Request r, CancellationToken ct)
    {
        if (r.Action == "draft")
        {
            if (r.Role != "customer") return Task.FromResult(DriverHost.Refused("forbidden", "only a customer drafts"));
            _ids[r.Instance!] = _service.Draft(r.Actor!);
            return Task.FromResult(DriverHost.Done());
        }
        if (!_ids.TryGetValue(r.Instance!, out var id)) return Task.FromResult(DriverHost.Unsupported($"{r.Instance} was never drafted, so it has no id"));
        var refusal = api ? new OrderApi(_service, bug).Post($"/orders/{id}/{r.Action}", r.Role!).Code : _service.Change(id, r.Action!, r.Role!);
        return Task.FromResult(refusal == null ? DriverHost.Done() : DriverHost.Refused(refusal));
    }

    public Task<Reply> ObserveAsync(Request r, CancellationToken ct)
    {
        var known = _ids.TryGetValue(r.Instance!, out var id);
        var inside = State(known ? _service.Status(id) : null);
        return Task.FromResult(api
            ? DriverHost.Ok(State(known ? new OrderApi(_service, bug).Get(id) : null)) with { Probe = new InsideReading(inside) }
            : DriverHost.Ok(inside));
    }

    private static string State(string? status) => status switch
    {
        null => "None",
        "draft" => "Draft",
        "submitted" => "Submitted",
        "approved" => "Approved",
        "rejected" => "Rejected",
        "cancelled" => "Cancelled",
        _ => status,
    };

    public Task ShutdownAsync() => Task.CompletedTask;
}
