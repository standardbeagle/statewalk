using Statewalk.Driver;

// A sample driver: binds the order model to a toy in-memory order service. A real driver calls a
// product through its API or UI; this one shows the shape. ORDER_BUG=cancel-submitted makes the service
// accept cancelling a submitted order, which the model forbids, to show a failure report.
return await DriverHost.RunAsync(new OrderDriver(Environment.GetEnvironmentVariable("ORDER_BUG")));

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

sealed class OrderDriver(string? bug) : IDriverHandler
{
    private OrderService _service = new(bug);
    private readonly Dictionary<string, int> _ids = new();

    public Reply Hello(Request request) => new() { Result = "ok", Driver = "order-sample", Adapters = ["memory"] };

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
        var refusal = _service.Change(id, r.Action!, r.Role!);
        return Task.FromResult(refusal == null ? DriverHost.Done() : DriverHost.Refused(refusal));
    }

    public Task<Reply> ObserveAsync(Request r, CancellationToken ct)
    {
        var status = _ids.TryGetValue(r.Instance!, out var id) ? _service.Status(id) : null;
        var state = status switch
        {
            null => "None",
            "draft" => "Draft",
            "submitted" => "Submitted",
            "approved" => "Approved",
            "rejected" => "Rejected",
            "cancelled" => "Cancelled",
            _ => status,
        };
        return Task.FromResult(DriverHost.Ok(state));
    }

    public Task ShutdownAsync() => Task.CompletedTask;
}
