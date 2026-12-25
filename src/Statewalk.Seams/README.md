# Statewalk.Seams

Pause points for driving [statewalk](https://github.com/standardbeagle/statewalk) race models through real code.

```csharp
// In the product: one call per atomic step a race can come between. Removed by the compiler unless the build
// defines STATEWALK_SEAMS, so a normal build carries no seam, not even a disabled check.
Seams.At("lease.proven");
```

```xml
<!-- The product's project. Build with -p:StatewalkSeams=true to keep the points (the driver's build). -->
<PackageReference Include="Statewalk.Seams" Version="1.4.0" PrivateAssets="all" />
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

The guide: [Finding races with pause points](https://dev.standardbeagle.com/testwalk/models/races/).
