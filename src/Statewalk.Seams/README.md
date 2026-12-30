# Statewalk.Seams

Pause points for driving [statewalk](https://github.com/standardbeagle/statewalk) race models through real code, and probes that say what
the code holds inside.

```csharp
// In the product: one call per atomic step a race can come between. Removed by the compiler unless the build
// defines STATEWALK_SEAMS, so a normal build carries no seam, not even a disabled check.
Seams.At("lease.proven");
```

```xml
<!-- The product's project. Build with -p:StatewalkSeams=true to keep the points (the driver's build). -->
<PackageReference Include="Statewalk.Seams" Version="1.11.0" PrivateAssets="all" />
```

```csharp
// In the driver (in-process): each model actor runs under its name; a point armed for it parks it.
using var seams = new SeamControl();
seams.Arm("A", "lease.proven");
var a = seams.Run("A", () => fleet.TakeLeaseAsync());
var b = seams.Run("B", () => fleet.TakeLeaseAsync());
await seams.SettleAsync("A", a);   // Parked at lease.proven, Ended, or Blocked (neither within 400 ms)
await seams.SettleAsync("B", b);
seams.Go("A");
```

`SeamDirectory` does the same across processes (each actor's process started with `EnvironmentFor(actor)`), and
`SeamsAbsence.Assert(assemblyPath, points)` is the test that proves a normal build carries none of it. The test project
that calls it references the package too and needs no `StatewalkSeams`: a test project always gets the package's assembly.

## Probes

```csharp
// In the product, where the value changes. Removed with its arguments from a normal build, like Seams.At.
Seams.Probe($"order.{id}.state", state);
```

```csharp
// In the driver's observe: the public reading decides, the probe is compared with it.
var reply = new Reply { Result = "ok", State = await page.StateOfAsync(id) };
return seams.TryProbed($"order.{id}.state", out var inside)
    ? reply with { Probe = new InsideReading(inside?.GetValue<string>()) }
    : reply;
```

`SeamDirectory.TryProbed` reads it across processes, from a file per name; call `ClearProbes` on a reset. Take both readings once the product is
at rest: one that is still on its way to the page is reported as a difference. Give `SeamsAbsence` the fixed part of a name (`"order."`).

The guide: [Finding races with pause points](https://dev.standardbeagle.com/testwalk/models/races/).
