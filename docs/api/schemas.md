# JSON schemas

Reference for every JSON payload shape used by the API. Field names are the JSON names as
serialised (WCF `DataMember`), which are PascalCase except where noted (GeoJSON and schematic
tags use lowercase / snake_case). Types are given as JSON types with the C# type in
parentheses where helpful.

Each type lists its source file. Unless stated otherwise, fields map 1:1 to `[DataMember]`
properties.

> **Reminder:** a non-finite time series number is `null` (from protocol `20261214`; before
> that, the bare tokens `INF`/`-INF`/`NaN`); gaps use `NoDataValue`; dates are strings. See
> [overview.md](overview.md#json-serialisation-notes).

---

## Status & lifecycle

### VeneerStatus
`ExchangeObjects/VeneerStatus.cs` · response of `GET /`

| Field | Type | Notes |
|-------|------|-------|
| `Version` | number (int) | Protocol version, e.g. `20260519` (`PROTOCOL_VERSION`) |
| `SourceVersion` | string | Source product version |
| `ProjectFile` | string | Project file name |
| `ProjectFullFilename` | string \| null | Absolute path, or `null` if unsaved |
| `Scenario` | string | Active scenario name |
| `Projection` | [ProjectionInfo](#projectioninfo) | Scenario projection |
| `PID` | number (int) | Host process id |
| `HostExe` | string | Host executable path |
| `User` | string | OS user name |
| `PluginsLoaded` | string[] | Paths of active plugins |

---

## Runs & results

### RunParameters
`ExchangeObjects/RunParameters.cs` · request body of `POST /runs`

A **flat, open key/value object** (implemented via `ISerializable`, not fixed `DataMember`s).
Each key is a property path on the scenario's running configuration, and is applied for that
run only. There is no fixed schema; the accepted keys depend on the configuration and the
Source version. A date property takes a `dd/MM/yyyy` string. See
[`POST /runs`](runs-and-results.md#post-runs--trigger-a-run) for the conversions and the
errors. Commonly used keys:

| Key | Type | Meaning |
|-----|------|---------|
| `StartDate` | string | Run start date, `dd/MM/yyyy` |
| `EndDate` | string | Run end date, `dd/MM/yyyy` |
| `_RunName` | string | Name for the resulting run (not a configuration property; ignored, with a warning, where the Source version does not support it) |
| `SelectedRecorderSets` | string[] | Recorder set names to select for this run only (not a configuration property). `[]` means the Current Recorder Tree only. An invalid value is a `400`. See [Choosing recorder sets for one run](runs-and-results.md#choosing-recorder-sets-for-one-run). **Added in protocol `20261019`.** |

```json
{ "StartDate": "01/01/1990", "EndDate": "31/12/2000" }
```

An empty object `{}` runs with the scenario's configured settings.

### RunLink
`ExchangeObjects/RunLink.cs` · element of the `GET /runs` array

| Field | Type | Notes |
|-------|------|-------|
| `RunName` | string | |
| `RunUrl` | string | e.g. `/runs/1` — follow for the summary |
| `DateRun` | string | Invariant-culture timestamp |
| `Scenario` | string | |
| `Status` | string | Run result indicator (e.g. `RanToCompletion`) |
| `StartDate` | string \| null | Configured start |
| `EndDate` | string \| null | Configured end |
| `TimeStep` | string \| null | Configured time step |

### RunSummary
`ExchangeObjects/RunSummary.cs` · response of `GET /runs/{runId}`

| Field | Type | Notes |
|-------|------|-------|
| `DateRun` | string | |
| `Name` | string | |
| `Scenario` | string | |
| `Number` | number (int) | Run number |
| `Status` | string | Run result indicator |
| `StartDate` / `EndDate` / `TimeStep` | string | Configuration metadata |
| `RunLog` | string[] | Captured log; each line is `[Level] timestep <sim-time>: message` (the `timestep <sim-time>` part is present only when the entry has a simulation timestep). Placeholder text for non-Veneer runs. |
| `LastStackTrace` | string \| null | Stack trace of the last log entry that carried one during the run; `null` if none (e.g. a clean run, or a non-Veneer run). |
| `Results` | [TimeSeriesLink](#timeserieslink)[] | Recorded outputs |

### TimeSeriesLink
`ExchangeObjects/TimeSeriesLink.cs` · element of `RunSummary.Results`

| Field | Type | Notes |
|-------|------|-------|
| `RunNumber` | number (int) | |
| `TimeSeriesName` | string | |
| `TimeSeriesUrl` | string | Ready-to-use time series URL |
| `NetworkElement` | string | |
| `RecordingElement` | string | |
| `RecordingVariable` | string | |
| `FunctionalUnit` | string \| null | |

### RunStatus
`ExchangeObjects/RunStatus.cs` · response of `GET /runs/status`

| Field | Type | Notes |
|-------|------|-------|
| `IsRunning` | boolean | |
| `CanCancel` | boolean | |
| `Scenario` | string | Only when running |
| `StartDate` / `EndDate` | string | Config dates (`yyyy-MM-dd`), only when running |
| `CurrentDate` | string | Live sim date (`yyyy-MM-dd HH:mm:ss`), only when running |
| `PercentComplete` | number | 0–100, only when running |

### SimulationFault
`ExchangeObjects/SimulationFault.cs` · fault body of `POST /runs` (400/409/500), `POST /runs/cancel` (500), `GET /runs/{runId}` (500), the time series `GET`s under `/runs/{runId}/location/…` (400/500), and `POST /functions/evaluate` (400/409)

| Field | Type | Notes |
|-------|------|-------|
| `Message` | string | |
| `StackTrace` | string | Present when the fault wraps a thrown exception |
| `Log` | string[] | Diagnostic messages captured from Source during the run. Present on the `400` and `500` faults of `POST /runs`, where it may be an empty array, and on the `500` of `GET /runs/{runId}` when recorded series could not be listed (one line per failure); omitted from the other faults. |

---

## Time series responses

The time series GET endpoints return a `TimeSeriesResponse` whose concrete type depends on the
request. All inherit the common metadata `TimeSeriesReponseMeta`.

### TimeSeriesReponseMeta (base)
`ExchangeObjects/TimeSeriesResponse.cs`

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | |
| `Units` | string | |
| `StartDate` / `EndDate` | string | |
| `TimeStep` | string | e.g. `Daily` |
| `NoDataValue` | number \| null | Sentinel for gaps |
| `Min` / `Max` / `Mean` / `Sum` | number \| null | Summary stats; `null` when non-finite (e.g. `Max` of a series holding +∞), or when the request had [`stats=false`](runs-and-results.md#leaving-out-the-stats) |

### SimpleTimeSeries
`ExchangeObjects/SimpleTimeSeries.cs` — extends the meta above with explicit dated events.
Returned for a single-match time series GET; also the request/response body for
`/variables/{name}/TimeSeries`.

| Field | Type | Notes |
|-------|------|-------|
| *(all meta fields)* | | |
| `Events` | [TimeSeriesEvent](#timeseriesevent)[] | Dated values |

### TimeSeriesEvent
`ExchangeObjects/TimeSeriesEvent.cs`

| Field | Type |
|-------|------|
| `Date` | string |
| `Value` | number \| null |

### TimeSeriesFullSummary
`ExchangeObjects/TimeSeriesResponse.cs` — the meta fields plus locators, with **no values**.
Returned as the element type of a `MultipleTimeSeries` when
[`?content=headers`](runs-and-results.md#the-content-query-parameter) is requested.

| Field | Type | Notes |
|-------|------|-------|
| *(all meta fields)* | | |
| `RunNumber` | number (int) | |
| `SingleURL` | string | URL of the individual series |
| `NetworkElement` / `RecordingElement` / `RecordingVariable` / `FunctionalUnit` | string | Locators |

### SlimTimeSeries
`ExchangeObjects/SlimTimeSeries.cs` — extends `TimeSeriesFullSummary` with the values only (no
per-event dates). Used in bulk/`__all__` retrieval and for `?content=full`.

| Field | Type | Notes |
|-------|------|-------|
| *(all `TimeSeriesFullSummary` fields)* | | |
| `Values` | (number \| null)[] | Values in series order; `null` where non-finite |

### MultipleTimeSeries
`ExchangeObjects/MultipleTimeSeries.cs` — wrapper returned when a request matches several
series (e.g. via `__all__`), or whenever
[`?content=`](runs-and-results.md#the-content-query-parameter) is supplied.

| Field | Type | Notes |
|-------|------|-------|
| `TimeSeries` | TimeSeriesReponseMeta[] | `SlimTimeSeries` entries normally; `TimeSeriesFullSummary` (no `Values`) under `?content=headers` |

---

## Functions & variables

### FunctionValue
`ExchangeObjects/FunctionValue.cs` · `GET /functions` (array), request of `PUT /functions/{name}`

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | Without `$` |
| `FullName` | string | With `$` |
| `Expression` | string | The only field applied on `PUT` |
| `Units` | string | |
| `InitialValue` | number | |
| `TimeOfEvaluation` | string | Flags-enum comma form, e.g. `"EndOfTimeStep, StartOfTimeStep"`. Read-only (ignored on `PUT`) |

### VariableSummary
`VariableSummary.cs` · `GET /variables` (array), `GET /variables/{name}`

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | Without `$` |
| `FullName` | string | With `$` |
| `VariableType` | string | e.g. `TimeSeriesVariable`, `LinearVariable` |
| `ID` | number (int) | |
| `VeneerSupported` | boolean | Whether the API can read/write this type |
| `VeneerDebugInfo` | string \| null | |
| `TimeSeries` | string \| null | URL to the variable's `/TimeSeries`, if applicable |
| `PiecewiseFunction` | string \| null | URL to the variable's `/Piecewise`, if applicable |
| `TimeSeriesDataSources` | object (map string→string) | Input set → data source URL |
| `TimeOfEvaluation` | string \| null | Time-of-evaluation flags for kinds that carry it; else `null` |
| `DateRange` | string \| null | Modelled-variable date-range setting (e.g. `"current time step"`); else `null` |

### SimplePiecewise
`ExchangeObjects/SimplePiecewise.cs` · `GET`/`PUT /variables/{name}/Piecewise`

| Field | Type | Notes |
|-------|------|-------|
| `XName` | string | X-axis label |
| `YName` | string | Y-axis label |
| `Entries` | number[][] | Array of `[x, y]` pairs |

The five types below back `POST /functions/evaluate` — see
[functions-and-variables.md](functions-and-variables.md#post-functionsevaluate) for the full
behaviour. Field names on all five are **lowercase**, like the GeoJSON types below, not
PascalCase like the rest of this page.

### EvaluateBinding
`ExchangeObjects/FunctionEvaluation.cs` · element of `EvaluateItem.bindings`

| Field | Type | Notes |
|-------|------|-------|
| `token` | string | The text to replace, verbatim as it appears in `expression` (e.g. `"$v_Rain"`). Required (missing → the whole request is rejected by the framework). |
| `value` | number | The literal to substitute, invariant-culture. Required (missing → the whole request is rejected by the framework); must be finite. |

A **list** of `{token, value}` pairs, not a `token → value` object — the server's JSON
serialiser (`DataContractJsonSerializer`) silently drops any object member whose name isn't a
legal XML name, which every `$`-prefixed token is.

### EvaluateItem
`ExchangeObjects/FunctionEvaluation.cs` · element of `EvaluateRequest.items`

| Field | Type | Notes |
|-------|------|-------|
| `id` | string | Client-assigned; echoed back on the matching result. Required. Need not be unique — duplicates are accepted; results come back in request order. |
| `date` | string | `yyyy-MM-dd`. Required. |
| `context` | string \| omitted | `Name` or `FullName` of an existing function whose folder the expression is evaluated in, so leaf names resolve relative to it. Omitted → no containing folder (only full names resolve). |
| `expression` | string | The Source function expression to evaluate. Required. |
| `bindings` | [EvaluateBinding](#evaluatebinding)[] \| omitted | Tokens to substitute before evaluation. Unbound built-ins are supplied by Veneer and lookup tables resolve; any other unbound reference is an item error (see [functions-and-variables.md](functions-and-variables.md#post-functionsevaluate)). |

### EvaluateRequest
`ExchangeObjects/FunctionEvaluation.cs` · request body of `POST /functions/evaluate`

| Field | Type | Notes |
|-------|------|-------|
| `items` | [EvaluateItem](#evaluateitem)[] | Up to `MAX_ITEMS` = 2000; more is `400 Bad Request`. Missing/`null` is treated as empty. |

### EvaluateResultItem
`ExchangeObjects/FunctionEvaluation.cs` · element of `EvaluateResponse.results`

| Field | Type | Notes |
|-------|------|-------|
| `id` | string | Copied from the matching request item. |
| `value` | number \| omitted | Present only on success. |
| `error` | string \| omitted | Present only on failure. Exactly one of `value`/`error` is present. A NaN/±Infinity result is reported as the error `"non-finite result"`. |

### EvaluateResponse
`ExchangeObjects/FunctionEvaluation.cs` · response body of `POST /functions/evaluate`

| Field | Type | Notes |
|-------|------|-------|
| `results` | [EvaluateResultItem](#evaluateresultitem)[] | One per request item, in request order. |

---

## Input sets & recorders

### InputSetSummary
`ExchangeObjects/InputSetSummary.cs` · `GET /inputSets` (array), request of `POST /inputSets` and `PUT /inputSets/{name}`

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | |
| `URL` | string | e.g. `/inputSets/Baseline` |
| `HierarchicalName` | string | |
| `Configuration` | string[] | Instruction strings the set applies |
| `ReloadOnRun` | boolean | |
| `Filename` | string \| null | Backing file, if any |

### RecordingInstructions
`ExchangeObjects/RecordingInstructions.cs` · request of `PUT /recorders`

| Field | Type | Notes |
|-------|------|-------|
| `RecordNone` | string[] | Selectors to stop recording |
| `RecordAll` | string[] | Selectors to start recording |

Selectors use the network-element grammar (`location/.../element/.../variable/...`, with
`__all__` wildcards and `@@` functional-unit suffixes).

### RecorderSetsSummary
`ExchangeObjects/RecorderSetsSummary.cs` · response of `GET /recorderSets` · **Added in protocol `20261019`.**

| Field | Type | Notes |
|-------|------|-------|
| `Sets` | string[] | The name of every recorder set the scenario defines, in Source's order, including the Current Recorder Tree on Source 5.16 and later. Empty when the scenario has no recorder set manager. |
| `Selected` | string[] | The names of the sets selected in the current configuration, in order. `[]` and `["Current Recorder Tree"]` both mean the tree alone governs recording. |

```json
{ "Sets": ["Current Recorder Tree", "SetX"], "Selected": ["SetX"] }
```

---

## Data sources

### SimpleDataGroupItem
`ExchangeObjects/DataSources/SimpleDataGroupItem.cs` · `GET /dataSources` (array),
`GET/POST/PUT /dataSources/{group}`

| Field | Type | Notes |
|-------|------|-------|
| `id` | string | Resource URL |
| `Name` | string | |
| `FullName` | string | |
| `Path` | string | |
| `ReloadMatchesOnName` | boolean | (newer Source versions) |
| `Items` | [SimpleDataItem](#simpledataitem)[] | |

### SimpleDataItem
`ExchangeObjects/DataSources/SimpleDataItem.cs` · element of `SimpleDataGroupItem.Items`; response of `GET /dataSources/{group}/{inputSet}`

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | |
| `InputSets` | string[] | Input sets this item applies to |
| `Details` | [SimpleDataDetails](#simpledatadetails)[] | |
| `DetailsAsCSV` | string | Inline data (CSV) for create/update |
| `UnitsForNewTS` | string | Units when creating a new series from CSV |
| `ReloadOnRun` | boolean | |
| `Filename` | string \| null | |
| `FilenameIsRelative` | boolean | |
| `UseName` | boolean | |

### SimpleDataDetails
`ExchangeObjects/DataSources/SimpleDataDetails.cs` · element of `SimpleDataItem.Details`; response of `GET /dataSources/{group}/{inputSet}/{item}` and `GET /dataSources/{group}/__all__/{name}` (array)

| Field | Type | Notes |
|-------|------|-------|
| `Name` | string | |
| `TimeSeries` | TimeSeriesReponseMeta | The actual series (a `SimpleTimeSeries` or slim form) |

---

## Tables, configuration & projection

### ModelTableIndex
`ExchangeObjects/ModelTableIndex.cs` · response of `GET /tables`

| Field | Type | Notes |
|-------|------|-------|
| `Tables` | ModelTableIndexItem[] | |

**ModelTableIndexItem**

| Field | Type |
|-------|------|
| `Name` | string |
| `Url` | string |

> `GET /tables/{table}` returns a serialised **`DataTable`** (rows/columns), not one of these
> DTOs. Request `text/csv` for a friendlier form.

### ProjectionInfo
`ExchangeObjects/ProjectionInfo.cs` · field of `VeneerStatus`; request of `PUT /projection`

| Field | Type | Notes |
|-------|------|-------|
| `Projection` | string | Projection name (e.g. `UTM`) |
| `Zone` | number (int) | |
| `Hemisphere` | string | `North` or `South` |

---

## GeoJSON types

These follow the GeoJSON spec, so field names are **lowercase**.

### GeoJSONNetwork
`ExchangeObjects/GeoJSONNetwork.cs` · response of `GET /network` and `GET /network/geographic`

| Field | Type | Notes |
|-------|------|-------|
| `type` | string | Always `"FeatureCollection"` |
| `features` | [GeoJSONFeature](#geojsonfeature)[] | Nodes, links, catchments |

### GeoJSONFeature
`ExchangeObjects/GeoJSONFeature.cs` · response of `GET /network/nodes/{id}` and `GET /network/link/{id}`; element of `features`

| Field | Type | Notes |
|-------|------|-------|
| `type` | string | Always `"Feature"` |
| `id` | string | Resource URL of the element |
| `geometry` | GeoJSONGeometry | `type` + `coordinates` |
| `properties` | object | See below |

**geometry.type** ∈ `Point`, `LineString`, `Polygon`, `MultiPoint`, `MultiLineString`,
`MultiPolygon`. `coordinates` nests accordingly (`[lon,lat]`, `[[lon,lat],...]`, …).

**properties** (a flat, open object; common keys):

| Key | Type | Applies to |
|-----|------|-----------|
| `name` | string | all |
| `feature_type` | string | `node` / `link` / `lateral_link` / `conveyance_link` / `catchment` |
| `icon` | string | nodes — `/resources/...` URL |
| `elevation` | number | nodes |
| `schematic_location` | number[] | nodes — `[x, y]` |
| `from_node` / `to_node` | string | links — node URLs |
| `left_node` / `right_node` | string | lateral/conveyance links — node URLs |
| `link` | string \| null | associated link URL |
| `areaInSquareMeters` | number | catchments |

### SchematicTagMap
`ExchangeObjects/SchematicTagMap.cs` · response of `GET /network/schematic.svg/tags`

| Field | Type | Notes |
|-------|------|-------|
| `viewBox` | number[] | SVG view box |
| `nodes` | SchematicNodeTag[] | |
| `links` | SchematicLinkTag[] | |

**SchematicNodeTag**: `name`, `tag_name`, `tags` (string[]), `icon_kind` (`svg`/`png`),
`icon_shape` (optional), `hg_value`.
**SchematicLinkTag**: `name`, `tag_name`, `tags` (string[]), `hg_value`.

---

## Scripting

### IronPythonScript
`RemoteScripting/IronPythonScript.cs` · request of `POST /ironpython`

| Field | Type | Notes |
|-------|------|-------|
| `Script` | string | IronPython source |
| `Debug` | boolean | Enable debug behaviour |

### IronPythonResponse
`RemoteScripting/IronPythonResponse.cs` · response of `POST /ironpython` and `POST /custom/{action}`

| Field | Type | Notes |
|-------|------|-------|
| `StandardOut` | string | Captured stdout |
| `StandardError` | string | Captured stderr |
| `Response` | [VeneerResponse](#veneerresponse) \| null | Script result (polymorphic) |
| `Exception` | [SimpleException](#simpleexception) \| null | Present when the script threw |

### SimpleException
`ExchangeObjects/SimpleException.cs`

| Field | Type | Notes |
|-------|------|-------|
| `ExceptionType` | string | Full type name |
| `Message` | string | |
| `StackTrace` | string | .NET stack trace |
| `PythonStackTrace` | string | Python stack trace |
| `InnerException` | SimpleException \| null | Recursive |

### VeneerResponse
`ExchangeObjects/VeneerResponse.cs` — polymorphic base for the `Response` field above. WCF
emits a type discriminator; the known subtypes are:

| Subtype | Shape |
|---------|-------|
| `StringResponse` | `{ "Value": string }` |
| `NumericResponse` | `{ "Value": number }` |
| `BooleanResponse` | `{ "Value": boolean }` |
| `ListResponse` | `{ "Value": VeneerResponse[] }` |
| `DictResponse` | `{ "Entries": [ { "Key": any, "Value": any } ] }` |
| `SimpleTimeSeries` / `SlimTimeSeries` / `MultipleTimeSeries` | see [time series](#time-series-responses) |
| `SimplePiecewise` | see [SimplePiecewise](#simplepiecewise) |
| `GeoJSONCoverage` | a GeoJSON `FeatureCollection` |

A client should branch on which fields are present (`Value` vs `Entries`) or on the WCF type
hint.
