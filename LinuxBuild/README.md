# LinuxBuild

SDK-style projects for building MODSIM's core libraries on Linux with the
.NET 8 SDK. Each project compiles exactly the sources listed in the
corresponding Visual Studio project, with the same assembly name, for
.NET Framework 4.8 (`net48`, through the
`Microsoft.NETFramework.ReferenceAssemblies` package), as the libraries in
pymodsim are built:

| Project | Builds |
|---|---|
| `ModelStatistics` | `A2CM/ModelStatistics/ModelStatistics.csproj` |
| `A2CM` | `A2CM/ASquared.csproj` |
| `libsim` | `ModsimMain/libsim/libsim.csproj` |
| `NetworkUtils` | `ModsimMain/NetworkUtils/NetworkUtils.csproj` |
| `ModsimModel` | `ModsimMain/ModsimModel/ModsimModel.csproj` |
| `XYFile` | `ModsimMain/XYFile/XYFile.csproj` |

The Visual Studio projects don't build on Linux: the .NET Framework 4.8
reference assemblies are missing there (error MSB3644). These projects
get them from the `Microsoft.NETFramework.ReferenceAssemblies` package.

These projects are used only on Linux. The Visual Studio projects and
solutions are unchanged, so building on Windows is as before.

## Build

```bash
dotnet build LinuxBuild/ModsimModel/ModsimModel.csproj -c Release -o <out_dir> -m:1
dotnet build LinuxBuild/XYFile/XYFile.csproj -c Release -o <out_dir> -m:1
```

The two builds together produce all six libraries in `<out_dir>`.

## Running on .NET 8 (e.g. through pythonnet)

The `net48` libraries run on the .NET 8 runtime. SQLite output needs the
Linux SQLite provider: copy `Microsoft.Data.Sqlite.dll`,
`SQLitePCLRaw.batteries_v2.dll`, `SQLitePCLRaw.core.dll`,
`SQLitePCLRaw.provider.e_sqlite3.dll`, `libe_sqlite3.so` and `runtimes/`
from pymodsim's `dlls` folder (same versions) into `<out_dir>`. Without
them, output initialization fails and the run is canceled ("Failed
initializing output") with return value 0.

Access (`.mdb`) output (`ver8MSDBOutputFiles`) needs `System.Data.OleDb`,
which is Windows-only; use SQLite output on Linux.

## Linux fixes in `NetworkUtils/ModelSupport.cs`

- Time series read from a database (`TimeseriesFromSQLite`,
  `PrepareLinkTSDict`, `PrepareNodeTSDict`): their error handlers called
  `MessageBox.Show`, so .NET could not compile them on Linux at run time and
  reading such models failed. They now call `ShowErrorMessage`, which shows
  the message box on Windows and reports a model error elsewhere.
- Time series written to a database (`TimeseriesToSQLite`, called when
  saving such a model): it called `MessageBox.Show`, so saving failed
  ("Could not load file or assembly 'System.Windows.Forms'"). Its error
  handler now calls `ShowErrorMessage`, and its two yes/no questions (asked
  only when `XYFileWriter.Write` is called with `checkTSDBCopy`) call
  `AskYesNo`, which asks in a message box on Windows; elsewhere it reports
  an error and throws, saying to save without `checkTSDBCopy`.
- The time series database is found ignoring the case of its file name
  (`FindFileIgnoreCase`), as on Windows. Before, a database named
  `….SQLite` was not found on Linux and the model ran with no time series
  data, without an error.
- Link output by link name (`LinkOutputQuery`, through `GetLinkNo`):
  `GetLinkNo` called `MessageBox.Show` for a name not in the output, so
  .NET could not compile it on Linux and every such query failed. It now
  calls `ShowErrorMessage`.

With these, all `ModsimTests/TestNetworks/DBTimeSeries` networks match
their expected outputs on Linux, and the 7 that read their time series
from a database save; each saved copy runs with the same outputs as the
original.
