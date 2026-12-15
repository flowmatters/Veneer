#if V3 || V4_0 || V4_1 || V4_2 || V4_3 || V4_4 || V4_5
#define BEFORE_RECORDING_ATTRIBUTES_REFACTOR
#endif

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.ServiceModel;
using System.ServiceModel.Channels;
using System.ServiceModel.Web;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Xml;
using FlowMatters.Source.Veneer;
using FlowMatters.Source.Veneer.DomainActions;
using FlowMatters.Source.Veneer.ExchangeObjects;
using FlowMatters.Source.Veneer.ExchangeObjects.DataSources;
using FlowMatters.Source.Veneer.Formatting;
using FlowMatters.Source.Veneer.Functions;
using FlowMatters.Source.Veneer.RemoteScripting;
using FlowMatters.Source.WebServer.ExchangeObjects;
using RiverSystem;
using RiverSystem.ApplicationLayer.Consumer.Forms;
using RiverSystem.ApplicationLayer.Interfaces;
using RiverSystem.Controls.Icons;
using RiverSystem.DataManagement.DataManager;
using RiverSystem.Functions;
using RiverSystem.Functions.Variables;
using RiverSystem.ManagedExtensions;
using RiverSystem.PreProcessing.ProjectionInfo;
using RiverSystem.ScenarioExplorer.ParameterSet;
using RiverSystem.ScenarioSets.RecorderSets;
using TIME.Core;
using TIME.DataTypes;
using TIME.DataTypes.Utils;
using TIME.Management;
using TIME.ScenarioManagement;

namespace FlowMatters.Source.WebServer
{
    [ServiceContract,ServiceBehavior(InstanceContextMode = InstanceContextMode.PerCall, ConcurrencyMode = ConcurrencyMode.Multiple, UseSynchronizationContext = false)]
    [ServiceKnownType(typeof(double[]))]
    [ServiceKnownType(typeof(double[][]))]
    [ServiceKnownType(typeof(double[][][]))]
    [ServiceKnownType(typeof(double[][][][]))]
    public class SourceService //: ISourceService
    {
        // Make these static to maintain state across instances
        private static Dictionary<int,CapturedRunLog> _runLogs = new Dictionary<int,CapturedRunLog>();
        internal static ScenarioInvoker _currentScenarioInvoker; // Track current running scenario invoker
        private static readonly object _runLock = new object(); // Thread safety for run operations

        private static RiverSystemScenario _sharedScenario;
        private static ServerLogListener _sharedLogGenerator; // Shared log generator
        private static IProjectHandler<RiverSystemProject> _sharedProjectHandler;
        private static bool _allowScript = false;
        private static bool _runningInGUI = true;
        private static CustomEndPoint[] _customEndpoints = null;

        /// <summary>
        /// Whether the service is hosted in the Source GUI (rather than VeneerCmd), for code with
        /// no service instance to ask: script helpers, say.
        /// </summary>
        internal static bool HostedInGui => _runningInGUI;

        // Backstop only. Hosts install this much earlier (VeneerCmd's entry point and the
        // in-Source plugin attribute); by the time SourceService is first touched, plugin
        // and project loading have already logged. See LogDispatchGuard.
        static SourceService()
        {
            LogDispatchGuard.Install();
        }

        public Dictionary<int,CapturedRunLog> RunLogs
        {
            get { return _runLogs; }
            set { _runLogs = value; }
        }

        public RiverSystemScenario Scenario { get; set; }
        private ScriptRunner scriptRunner = new ScriptRunner();

        public bool AllowScript { get; set; }
        public bool RunningInGUI { get; set; }
        public event ServerLogListener LogGenerator
        {
            add { _sharedLogGenerator += value; }
            remove { _sharedLogGenerator -= value; }
        }
        public IProjectHandler<RiverSystemProject> ProjectHandler { get; set; }

        public SourceService()
        {
            AllowScript = _allowScript;
            RunningInGUI = _runningInGUI;
            _customEndpoints?.ForEachItem(RegisterEndPoint);
            // Get the shared scenario from a static location
            // You'll need to ensure the scenario is accessible statically
            Scenario = _sharedScenario;
            ProjectHandler = _sharedProjectHandler;
        }

        private static RiverSystemScenario GetCurrentScenario()
        {
            // Implementation depends on how you manage the current scenario
            // This might need to be passed through a static property or service locator
            return ProjectManager.Instance?.CurrentRiverSystemScenarioProxy?.riverSystemScenario;
        }

        public static void InitializeSharedState(
            RiverSystemScenario scenario, IProjectHandler<RiverSystemProject> projectHandler,
            bool allowScript = false, bool runningInGUI = true,
            CustomEndPoint[] customEndpoints = null)
        {
            _sharedScenario = scenario;
            _sharedProjectHandler = projectHandler;
            _allowScript = allowScript;
            _runningInGUI = runningInGUI;
            _customEndpoints = customEndpoints;
        }

        public static void UpdateSharedScenario(RiverSystemScenario scenario)
        {
            _sharedScenario = scenario;
        }

        public static void SetLogHandler(ServerLogListener logHandler)
        {
            _sharedLogGenerator = logHandler;
        }

        [OperationContract]
        [WebInvoke(Method = "OPTIONS", UriTemplate = "*")]
        public void GetOptions()
        {
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Methods", "GET");
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Methods", "PUT");
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Methods", "POST");
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Methods", "DELETE");

            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Headers", "Content-Type, Accept");
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Max-Age", "1728000");
        }

        [OperationContract]
        [WebGet(UriTemplate = "/", ResponseFormat = WebMessageFormat.Json)]
        public VeneerStatus GetRoot()
        {
//            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            Log("Requested /", LogLevel.Debug);
            return new VeneerStatus(Scenario);
        }

        [OperationContract]
                        [WebInvoke(Method = "POST", UriTemplate = "/shutdown")]
                        public void ShutdownServer()
        {
            Log("Shutdown Requested");
            if (!RunningInGUI)
            {
                Environment.Exit(0);
            }
            else
            {
                Log("Shutdown not supported", LogLevel.Warning);
            }

            throw new Exception("Shutdown not supported");
        }

        [OperationContract]
        [WebInvoke(Method="POST",UriTemplate=UriTemplates.Scenario)]
        public void SetScenario(string scenario)
        {
            if (RunningInGUI)
            {
                throw new InvalidOperationException("Cannot set scenario when running Veneer in Source user interface");
            }

            // TODO Prevent changing during a simulation!

            Log($"Setting scenario: {scenario}");
            var scenarios = Scenario.RiverSystemProject.GetRSScenarios();
            RiverSystemScenario newScenario;
            int scenarioIdx;
            bool isInt = Int32.TryParse(scenario, out scenarioIdx);
            if (isInt)
            {
                newScenario = scenarios[scenarioIdx].riverSystemScenario;
            }
            else
            {
                newScenario = scenarios.First(sc=>sc.ScenarioName==scenario).riverSystemScenario;
            }
            Scenario = newScenario;
            _sharedScenario = newScenario;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.Files)]
        public Stream GetFile(string fn)
        {
            Log(string.Format("Requested {0}",fn));

            MemoryStream ms = new MemoryStream();
            string basePath = Scenario.Project.FileDirectory;
            string filename = basePath + "\\" + fn;
            WebOperationContext.Current.OutgoingResponse.ContentType = ResourceHelpers.ContentTypeForFilename(filename);
            byte[] contents = File.ReadAllBytes(filename);
            ms.Write(contents,0,contents.Length);
            ms.Position = 0;
            return ms;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.FilesQuery)]
        public Stream GetFileQuery(string fn, string version)
        {
            return GetFile(fn);
        }

        [OperationContract]
        [WebInvoke(Method="GET",UriTemplate = UriTemplates.Resources)]
        public Stream GetResource(string resourceName)
        {
            Log(string.Format("Requested resource {0}", resourceName));
            MemoryStream ms = new MemoryStream();
            Assembly rsFormsAssembly = Assembly.GetEntryAssembly();

            Bitmap resource = ResourceHelpers.FindByName(resourceName);

            resource.Save(ms, ImageFormat.Png);
            ms.Position = 0;
            WebOperationContext.Current.OutgoingResponse.ContentType = "image/png";
            return ms;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.Network)]
        public GeoJSONNetwork GetNetwork()
        {
            Log("Requested network");
//            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            return new GeoJSONNetwork(Scenario.Network);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.NetworkGeographic)]
        public GeoJSONNetwork GetNetworkGeographic()
        {
            Log("Requested network in geographic coordinates");
            //            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            return NetworkToGeographic.ToGeographic(Scenario.Network,Scenario.GeographicData.Projection as AbstractProjectionInfo);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.SchematicSvg)]
        public Stream GetSchematicSvg()
        {
            Log("Requested schematic SVG");
            if (Scenario == null)
                return WriteJsonError(HttpStatusCode.NotFound, "no scenario loaded");

            var schematic = ScriptHelpers.GetSchematic(Scenario);
            if (schematic == null || schematic.ExistingFeatureShapeProperties == null ||
                schematic.ExistingFeatureShapeProperties.Count == 0)
            {
                return WriteJsonError(HttpStatusCode.NotFound,
                    "scenario has no schematic; use /network for geographic coordinates");
            }

            var resourceBaseUrl = GetResourceBaseUrl();
            var result = SchematicSvgBuilder.Build(Scenario.Network, schematic, resourceBaseUrl);
            WebOperationContext.Current.OutgoingResponse.ContentType = "image/svg+xml";
            return new MemoryStream(Encoding.UTF8.GetBytes(result.Svg));
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.SchematicSvgTags)]
        public SchematicTagMap GetSchematicSvgTags()
        {
            Log("Requested schematic SVG tags");
            if (Scenario == null)
            {
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.NotFound;
                return null;
            }

            var schematic = ScriptHelpers.GetSchematic(Scenario);
            if (schematic == null || schematic.ExistingFeatureShapeProperties == null ||
                schematic.ExistingFeatureShapeProperties.Count == 0)
            {
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.NotFound;
                return null;
            }

            var result = SchematicSvgBuilder.Build(Scenario.Network, schematic, GetResourceBaseUrl());
            return result.Sidecar;
        }

        private static Stream WriteJsonError(HttpStatusCode status, string message)
        {
            WebOperationContext.Current.OutgoingResponse.StatusCode = status;
            WebOperationContext.Current.OutgoingResponse.ContentType = "application/json";
            var json = "{\"error\":\"" + message.Replace("\"", "\\\"") + "\"}";
            return new MemoryStream(Encoding.UTF8.GetBytes(json));
        }

        private static string GetResourceBaseUrl()
        {
            // Scheme + authority of the request that hit us; used to make PNG icon hrefs absolute so
            // the dashboard widget (which inlines the SVG into its own document) can still resolve them.
            var uri = WebOperationContext.Current.IncomingRequest.UriTemplateMatch.RequestUri;
            return uri.GetLeftPart(UriPartial.Authority);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.Node)]
        public GeoJSONFeature GetNode(string nodeId)
        {
            Log(string.Format("Requested node {0} (NOT IMPLEMENTED)", nodeId));
            return null;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.Link)]
        public GeoJSONFeature GetLink(string linkId)
        {
            Log(string.Format("Requested link {0} (NOT IMPLEMENTED)", linkId));
            return null;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.Runs)]
        public RunLink[] GetRunList()
        {
            Log("Requested run list");
//            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            var runs = Scenario.Project.ResultManager.AllRuns().ToArray();
            RunLink[] links = new RunLink[runs.Length];
            for(int i = 0; i < runs.Length; i++)
            {
                var run = runs[i];
                var meta = run.MetaData;
                links[i] = new RunLink
                    {
                        RunName = run.Name,
                        RunUrl = "/runs/" + run.RunNumber,
                        DateRun = run.DateRun.ToString(CultureInfo.InvariantCulture),
                        Scenario = run.Scenario.Name,
                        Status = run.RunResultIndicator.ToString(),
                        StartDate = meta.ContainsKey("ConfigurationStartDate") ? meta["ConfigurationStartDate"]?.ToString() : null,
                        EndDate = meta.ContainsKey("ConfigurationEndDate") ? meta["ConfigurationEndDate"]?.ToString() : null,
                        TimeStep = meta.ContainsKey("ConfigurationTimeStep") ? meta["ConfigurationTimeStep"]?.ToString() : null
                    };
            }

            Log(string.Format("Requested /runs, returning links to {0} runs",links.Length));
            return links;
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = UriTemplates.Runs,
         RequestFormat = WebMessageFormat.Json,ResponseFormat = WebMessageFormat.Json)]
        [FaultContract(typeof(SimulationFault))]
        public void TriggerRun(RunParameters parameters)
        {
            Log("Triggering a run.");

            ConcurrentQueue<string> messages = new ConcurrentQueue<string>();
            object stackTraceLock = new object();
            string lastStackTrace = null;
            LogAction runLogger = (sender, args) =>
            {
                messages.Enqueue(RunLogFormatter.Format(args.Entry));
                var stackTrace = args.Entry.StackTrace;
                if (!string.IsNullOrEmpty(stackTrace))
                {
                    // MessageRecieved can fire from multiple threads; guard so "last" is well-defined.
                    lock (stackTraceLock)
                    {
                        lastStackTrace = stackTrace;
                    }
                }
            };
            HashSet<int> runNumbersBefore = null;
            ScenarioInvoker invoker;

            lock (_runLock)
            {
                // Non-null means a run is claimed or in progress: it is set below, under _runLock,
                // before RunScenario starts, and released in the finally. IsRunning would miss the
                // gap between the claim and RunScenario starting its task, letting a second POST
                // /runs replace the claim. The same guard as EvaluateFunctions.
                if (_currentScenarioInvoker != null)
                {
                    throw new WebFaultException<SimulationFault>(
                        new SimulationFault(new InvalidOperationException("A simulation is already running. Cancel the current run before starting a new one.")),
                        HttpStatusCode.Conflict);
                }

                // A run whose task was still executing when RunScenario finished (a cancel whose
                // wait timed out, or an exception that left Execute running) has released its claim,
                // and its recorder set selection is restored only when the task stops. A run started
                // before then would overlap that Execute, and could snapshot its applied selection.
                if (ScenarioInvoker.IsRestorePending)
                {
                    throw new WebFaultException<SimulationFault>(
                        new SimulationFault(new InvalidOperationException("A previous simulation is still stopping. Try again once it has stopped.")),
                        HttpStatusCode.Conflict);
                }

                // Nothing that can throw between here and the try: the finally is what releases this claim, and both this check and evaluate refuse while it is set.
                invoker = new ScenarioInvoker { Scenario = Scenario };
                _currentScenarioInvoker = invoker;
            }

            try
            {
                TIME.Management.Log.MessageRecieved += runLogger;

                // Snapshot the existing runs so we can detect whether this invocation actually
                // produced a new one. RunManager.Execute() can return without throwing yet abort the
                // simulation internally (e.g. a data file fails to load), reporting the cause only
                // through the log stream captured above.
                runNumbersBefore = new HashSet<int>(
                    Scenario.Project.ResultManager.AllRuns().Select(run => run.RunNumber));

                try
                {
                    invoker.RunScenario(parameters, RunningInGUI, _sharedLogGenerator);
                }
                finally
                {
                    // Added here, while runLogger is still attached and before any
                    // messages.ToArray(), so the run's log always carries them. A deferred restore
                    // finishes after this and reaches the console or GUI log only.
                    foreach (var restoreError in invoker.RestoreErrors)
                        messages.Enqueue(RunLogFormatter.FormatLine(LogType.Error.ToString(), null, restoreError));
                }
            }
            catch (InvalidRunParameterException e)
            {
                Log("Run refused: " + e.Message, LogLevel.Warning);
                throw new WebFaultException<SimulationFault>(
                    new SimulationFault(e) { Log = messages.ToArray() },
                    HttpStatusCode.BadRequest);
            }
            catch (Exception e)
            {
                Log("Run Failed", LogLevel.Error);
                Log(e.Message, LogLevel.Error);
                Log(e.StackTrace, LogLevel.Error);
                throw new WebFaultException<SimulationFault>(
                    new SimulationFault(e) { Log = messages.ToArray() },
                    HttpStatusCode.InternalServerError);
            }
            finally
            {
                TIME.Management.Log.MessageRecieved -= runLogger;
                lock (_runLock)
                {
                    _currentScenarioInvoker = null; // Clear reference when done
                }
            }

            var allRuns = Scenario.Project.ResultManager.AllRuns();
            var newRun = allRuns.LastOrDefault(run => !runNumbersBefore.Contains(run.RunNumber));

            if (newRun == null)
            {
                // The run completed without throwing but added no result. Surface the captured log
                // (which holds the real diagnostic) instead of returning an opaque error.
                Log("Run completed without producing a result.", LogLevel.Error);
                throw new WebFaultException<SimulationFault>(
                    new SimulationFault(
                        "The simulation finished without producing a run. See the log for the cause (e.g. missing or unreadable input data).",
                        messages.ToArray()),
                    HttpStatusCode.InternalServerError);
            }

            RunLogs[newRun.RunNumber] = new CapturedRunLog
            {
                Messages = messages.ToArray(),
                LastStackTrace = lastStackTrace
            };

            WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.Redirect;
            WebOperationContext.Current.OutgoingResponse.Headers.Add("Location",
                                                                     WebOperationContext.Current.IncomingRequest.Headers
                                                                         ["Location"] +
                                                                     String.Format("runs/{0}", newRun.RunNumber));
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = "/runs/cancel")]
        public void CancelRun()
        {
            Log("Cancel run requested.");

            ScenarioInvoker currentInvoker;
            lock (_runLock)
            {
                currentInvoker = _currentScenarioInvoker;
            }

            if (currentInvoker == null)
            {
                Log("No active run to cancel.", LogLevel.Warning);
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.NotFound;
                WebOperationContext.Current.OutgoingResponse.StatusDescription = "No active run to cancel";
                return;
            }

            if (!currentInvoker.IsRunning)
            {
                Log("No running simulation to cancel.", LogLevel.Warning);
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.BadRequest;
                WebOperationContext.Current.OutgoingResponse.StatusDescription = "No running simulation to cancel";
                return;
            }

            try
            {
                currentInvoker.CancelRun();
                Log("Cancellation request sent to running simulation.", LogLevel.Warning);
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.OK;
            }
            catch (Exception e)
            {
                Log($"Error cancelling run: {e.Message}", LogLevel.Error);
                throw new WebFaultException<SimulationFault>(new SimulationFault(e), HttpStatusCode.InternalServerError);
            }
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/runs/status", ResponseFormat = WebMessageFormat.Json)]
        public RunStatus GetRunStatus()
        {
            Log("Requested run status.", LogLevel.Debug);
            ScenarioInvoker currentInvoker;
            lock (_runLock)
            {
                currentInvoker = _currentScenarioInvoker;
            }

            bool isRunning = currentInvoker?.IsRunning ?? false;

            var result = new RunStatus
            {
                IsRunning = isRunning,
                CanCancel = isRunning
            };

            if (!isRunning) return result;
            // Populate scenario information

            result.Scenario = Scenario.Name ?? "Unknown Scenario";

            // Get start and end dates from the current configuration
            var config = Scenario.CurrentConfiguration;
            if (config != null)
            {
                result.StartDate = config.StartDate.ToString("yyyy-MM-dd");
                result.EndDate = config.EndDate.ToString("yyyy-MM-dd");

                result.PercentComplete = currentInvoker.GetPercentComplete();
                result.CurrentDate = currentInvoker.CurrentSimulationDate.ToString("yyyy-MM-dd HH:mm:ss");
            }
            else
            {
                result.StartDate = "Not configured";
                result.EndDate = "Not configured";
            }

            // Get recent log messages
            //lock (_logLock)
            //{
            //    result.Logs = _recentLogMessages.ToArray();
            //}

            return result;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.RunResults)]
        public RunSummary GetRunResults(string runId)
        {
            Log(String.Format("Requested run results ({0})",runId));
//            WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            try
            {
                return RunResults(runId);
            }
            catch (WebFaultException<SimulationFault>)
            {
                throw;
            }
            catch (Exception e)
            {
                // Left to WCF, this would be an HTTP 400 with an HTML page and nothing logged.
                Log(string.Format("Could not build the summary of run {0}: {1}", runId, e.Message), LogLevel.Error);
                Log(e.ToString(), LogLevel.Error);
                throw new WebFaultException<SimulationFault>(new SimulationFault(e), HttpStatusCode.InternalServerError);
            }
        }

        private RunSummary RunResults(string runId)
        {
            string msg = "";
            string[] log;
            string lastStackTrace = null;
            Run run = RunsForId(runId)[0];

            if (runId.ToLower() == "latest")
            {
                msg = "latest run";
            }
            else
            {
                msg = string.Format("run with id={0}", runId);
//                var idx = int.Parse(runId) - 1;
//                log = RunLogs[idx];
            }

            Log("Requested " + msg);

            if (run == null)
            {
                Log(string.Format("Run {0} not found", runId));
                ResourceNotFound();
                return null;
            }

            if (RunLogs.ContainsKey(run.RunNumber))
            {
                var captured = RunLogs[run.RunNumber];
                log = captured.Messages;
                lastStackTrace = captured.LastStackTrace;
            }
            else
            {
                log = new []
                {
                    "Run log not available",
                    "Run log only available through Veneer for runs triggered in Veneer"
                };
            }

            var result = new RunSummary(run);
            if (result.Skipped.Count > 0)
            {
                // Fail rather than return a partial list the client cannot tell from a complete one.
                var fault = SkippedResultsFault(run.RunNumber, result.Skipped);
                Log(fault.Message, LogLevel.Error);
                foreach (var line in fault.Log)
                    Log("  " + line, LogLevel.Error);
                Log(fault.StackTrace, LogLevel.Error);
                throw new WebFaultException<SimulationFault>(fault, HttpStatusCode.InternalServerError);
            }
            result.RunLog = log;
            result.LastStackTrace = lastStackTrace;
            return result;
        }

        /// <summary>
        /// The fault for a run summary with recorded results that could not be listed: the count
        /// and first failure in Message, one line per failure (up to a limit) in Log, and the
        /// first failure in full in StackTrace.
        /// </summary>
        internal static SimulationFault SkippedResultsFault(int runNumber, List<RunSummary.SkippedResult> skipped)
        {
            const int listed = 20;
            Func<RunSummary.SkippedResult, string> describe =
                s => string.Format("{0}: {1}: {2}", s.Row, s.Error.GetType().Name, s.Error.Message);

            var lines = skipped.Take(listed).Select(describe).ToList();
            if (skipped.Count > listed)
                lines.Add(string.Format("... and {0} more", skipped.Count - listed));

            return new SimulationFault(
                string.Format("{0} recorded result(s) of run {1} could not be listed. First: {2}",
                    skipped.Count, runNumber, describe(skipped[0])),
                lines.ToArray())
            {
                StackTrace = skipped[0].Error.ToString()
            };
        }

        // TODO: Can't delete a run. Should delete a job which may contain multiple runs.
        [OperationContract]
        [WebInvoke(Method = "DELETE", UriTemplate = UriTemplates.RunResults)]
        public void DeleteRun(string runId)
        {
            runId = runId.ToLower();
            Log(String.Format("Deleting run results ({0})", runId));
            int id = -1;
            if (runId == "all")
            {
                Scenario.Project.ResultManager.AllRuns().Select(r=>r.RunNumber).Reverse().ForEachItem(r=>DeleteRun(r.ToString()));
                return;
            }
            else if (runId == "latest")
            {
                id = Scenario.Project.ResultManager.AllRuns().Last().RunNumber;
            }
            else
            {
                id = int.Parse(runId);
                //RunLogs.Remove(id);
            }
            RunLogs.Remove(id);

#if V3 || V4
            Scenario.Project.ResultManager.RemoveRun(id);
#else
            var job = Scenario.Project.ResultManager.AllJobs.FirstOrDefault(j=>ListExtensions.FirstOrDefault(j.Runs,r=>r.RunNumber==id)!=null);
            if (job != null)
            {
                // RemoveJob raises RunDeleted, and the GUI's Results Manager removes the run from
                // its tree in response: a change to a WPF-bound collection, which must happen on
                // the UI thread. See GuiThread.
                OnGuiThread(() => Scenario.Project.ResultManager.RemoveJob(job));
            }
#endif
        }

        private Run[] RunsForId(string id)
        {
            if(id.ToLower() == "latest")
                return new Run[] {Scenario.Project.ResultManager.AllRuns().LastOrDefault()};

            if (id.ToLower() == UriTemplates.MatchAll.ToLower())
            {
                var x = Scenario.Project.ResultManager.AllRuns();
                return x.ToArray();
            }
            return new Run[] { Scenario.Project.ResultManager.AllRuns().FirstOrDefault(x => x.RunNumber.ToString(CultureInfo.InvariantCulture) == id)};
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json, UriTemplate = UriTemplates.TimeSeries)]
        public TimeSeriesResponse GetTimeSeries(string runId, string networkElement, string recordingElement,
                                              string variable,string fromDate, string toDate,string precision,
                                              string content, string aggregation, string aggfn, string stats)
        {
            Log(String.Format("Requested time series {0}/{1}/{2}/{3}",runId,networkElement,recordingElement,variable));
            return GetTimeSeriesInternal(runId, networkElement, recordingElement, variable, aggregation, aggfn, fromDate, toDate,precision,content,stats);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json,
            UriTemplate = UriTemplates.AggregatedTimeSeries)]
        public TimeSeriesResponse GetAggregatedTimeSeries(string runId, string networkElement, string recordingElement,
                                              string variable, string aggregation, string fromDate, string toDate, string precision,
                                              string content, string stats)
        {
            Log(String.Format("Requested {4} time series {0}/{1}/{2}/{3}", runId, networkElement, recordingElement, variable,aggregation));
            return GetTimeSeriesInternal(runId, networkElement, recordingElement, variable, aggregation,"sum" , fromDate,toDate,precision,content,stats);
        }

        private TimeSeriesResponse GetTimeSeriesInternal(string runId, string networkElement, string recordingElement,
            string variable, string aggregation,string aggregationFunction, string fromDate, string toDate, string precision,
            string content, string stats)
        {
            try
            {
                return GetTimeSeriesCore(runId, networkElement, recordingElement, variable, aggregation,
                    aggregationFunction, fromDate, toDate, precision, content, stats);
            }
            catch (WebFaultException<SimulationFault>)
            {
                throw;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Unhandled, WCF answers with its generic HTML "Request Error" page and a 400, which
                // reads as the client's mistake and says nothing. Say what failed, as JSON.
                Log("Time series request failed: " + e, LogLevel.Error);
                throw Fault(HttpStatusCode.InternalServerError, e);
            }
        }

        private TimeSeriesResponse GetTimeSeriesCore(string runId, string networkElement, string recordingElement,
            string variable, string aggregation,string aggregationFunction, string fromDate, string toDate, string precision,
            string content, string stats)
        {
            // ?content= modes. Both force the MultipleTimeSeries shape regardless of match count,
            // so a single-series fetch is compact and carries its own locator fields.
            var headersOnly = string.Equals(content, "headers", StringComparison.OrdinalIgnoreCase);
            var forceMultiple = headersOnly ||
                                string.Equals(content, "full", StringComparison.OrdinalIgnoreCase);

            if (content != null && !forceMultiple)
            {
                // An unrecognised mode is a 400, never a silent fall-through to full.
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.BadRequest;
                return null;
            }

            // ?stats=false leaves Min/Max/Mean/Sum out (written as null). On stored run results they
            // are most of a headers listing's time, and a client enumerating a run rarely needs them.
            bool includeStats;
            if (!TryParseStats(stats, out includeStats))
                throw Fault(HttpStatusCode.BadRequest, new ArgumentException(
                    string.Format("stats must be true or false ({0})", stats)));

            // A headers listing enumerates a whole run, and on a large model it has been slow: time
            // its phases (log only) so one request shows where the time goes.
            var timings = headersOnly ? new MatchTimings() : null;
            var matching = System.Diagnostics.Stopwatch.StartNew();
            Tuple<TimeSeriesLink, TimeSeries>[] result = MatchTimeSeries(runId, networkElement, recordingElement, variable, timings);
            matching.Stop();

            if (fromDate != null || toDate != null)
            {
                DateTime? from, to;
                try
                {
                    from = ParsePartialDate(fromDate, false);
                    to = ParsePartialDate(toDate, true);
                }
                catch (Exception e) when (IsBadWindowDate(e))
                {
                    throw Fault(HttpStatusCode.BadRequest, new ArgumentException(
                        string.Format("from/to must be yyyy, yyyy-MM or yyyy-MM-dd ({0})", e.Message), e));
                }
                if (from.HasValue && to.HasValue && from.Value > to.Value)
                    throw Fault(HttpStatusCode.BadRequest, new ArgumentException(
                        string.Format("from ({0}) is after to ({1})", fromDate, toDate)));

                // One log line per request, not per series: a windowed __all__ request on a model
                // where extract always fails would otherwise write thousands.
                var fallbacks = new List<Tuple<string, Exception>>();
                result = TransformTimeSeriesCollection(result, (TimeSeries ts) => TimeSeriesWindow.Extract(
                    ts, from ?? ts.Start, to ?? ts.End, e => fallbacks.Add(Tuple.Create(ts.name, e))));
                if (fallbacks.Count > 0)
                    Log(string.Format("TimeSeries.extract failed for {0} series, windowed by index instead. First, {1}: {2}",
                        fallbacks.Count, fallbacks[0].Item1, fallbacks[0].Item2), LogLevel.Warning);
            }

            if (aggregation != null)
            {
                aggregationFunction = aggregationFunction ?? "sum";
                result = TransformTimeSeriesCollection(result, ts => AggregateTimeSeries(ts, aggregation, aggregationFunction));
            }

            if (precision != null)
            {
                int decimalPlaces;
                if (!Int32.TryParse(precision, NumberStyles.Integer, CultureInfo.InvariantCulture, out decimalPlaces))
                    throw Fault(HttpStatusCode.BadRequest, new ArgumentException(
                        string.Format("precision must be an integer ({0})", precision)));
                // In a headers listing rounding only changes the stats; without them it would copy
                // every series for nothing.
                if (!headersOnly || includeStats)
                    result = TransformTimeSeriesCollection(result, ts => ts.Round(decimalPlaces) as TimeSeries);
            }

            if (result.Length == 1 && !forceMultiple)
                return SimpleTimeSeries(result[0].Item2, includeStats);
            var summarising = System.Diagnostics.Stopwatch.StartNew();
            var response = CreateMultipleTimeSeries(result, !headersOnly, includeStats);
            summarising.Stop();
            if (timings != null)
                Log(string.Format(CultureInfo.InvariantCulture,
                    "Headers for run {0}: {1} series, stats {7}; matching {2} ms (row filtering {3} ms, results lookup {4} ms, links {5} ms); summaries {6} ms",
                    runId, result.Length, matching.ElapsedMilliseconds, timings.Rows.ElapsedMilliseconds,
                    timings.Lookup.ElapsedMilliseconds, timings.Links.ElapsedMilliseconds, summarising.ElapsedMilliseconds, includeStats ? "on" : "off"));
            return response;
        }

        /// <summary>Where a headers listing spends its time inside <see cref="MatchTimeSeries"/>. The
        /// response's serialization happens after the operation returns and is not covered: compare
        /// the logged total against the client's own wall-clock time for it.</summary>
        private sealed class MatchTimings
        {
            public readonly System.Diagnostics.Stopwatch Rows = new System.Diagnostics.Stopwatch();
            public readonly System.Diagnostics.Stopwatch Lookup = new System.Diagnostics.Stopwatch();
            public readonly System.Diagnostics.Stopwatch Links = new System.Diagnostics.Stopwatch();
        }

        /// <summary>
        /// The <c>stats</c> query value: absent or <c>true</c> keeps Min/Max/Mean/Sum, <c>false</c>
        /// leaves them out (any case). Anything else is refused, so a typo is not silently ignored.
        /// </summary>
        internal static bool TryParseStats(string stats, out bool includeStats)
        {
            includeStats = stats == null || string.Equals(stats, "true", StringComparison.OrdinalIgnoreCase);
            return includeStats || string.Equals(stats, "false", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>A from/to value <see cref="ParsePartialDate"/> refused: the client's error (400).</summary>
        internal static bool IsBadWindowDate(Exception e) =>
            e is FormatException || e is OverflowException || e is ArgumentException;

        private Tuple<TimeSeriesLink, TimeSeries>[] TransformTimeSeriesCollection(
            Tuple<TimeSeriesLink, TimeSeries>[] collection, Func<TimeSeries, TimeSeries> transform)
        {
            return collection.Select(pair=>new Tuple<TimeSeriesLink,TimeSeries>(pair.Item1,transform(pair.Item2))).ToArray();
        }

        internal static DateTime? ParsePartialDate(string dateString, bool endOfPeriod)
        {
            if (dateString == null)
            {
                return null;
            }

            var components = dateString.Split('-').Select(Int32.Parse).ToList();
            if (components.Count == 1)
            {
                components.Add(endOfPeriod?12:1);
                components.Add(endOfPeriod?31:1);
            } else if (components.Count == 2)
            {
                components.Add(endOfPeriod?DateTime.DaysInMonth(components[0],components[1]):1);
            }

            return new DateTime(components[0], components[1], components[2]);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", ResponseFormat = WebMessageFormat.Json,
            UriTemplate = UriTemplates.TabulatedResults)]
        public DataTable GetTabulatedResults(string runId, string networkElement, string recordingElement,
                                              string variable, string functions)
        {
            Log(String.Format("Requested tabulated results {0}/{1}/{2}/{3} with functions={4}", runId, networkElement, recordingElement, variable, functions));
            Tuple<TimeSeriesLink, TimeSeries>[] results = MatchTimeSeries(runId, WebUtility.HtmlDecode(networkElement), WebUtility.HtmlDecode(recordingElement), WebUtility.HtmlDecode(variable));

            var theFunctions = functions.Split(',');
            if (functions == UriTemplates.MatchAll)
            {
                theFunctions = TimeSeriesFunctions.Functions.Keys.ToArray();
            }

            return TimeSeriesFunctions.TabulateResults(theFunctions, results,
                runId == UriTemplates.MatchAll,
                networkElement == UriTemplates.MatchAll,
                recordingElement == UriTemplates.MatchAll,
                variable == UriTemplates.MatchAll);
        }

        private TimeSeriesResponse CreateMultipleTimeSeries(Tuple<TimeSeriesLink, TimeSeries>[] result,
            bool includeValues = true, bool includeStats = true)
        {
            if (result.Length == 0)
                return TimeSeriesNotFound();
            return new MultipleTimeSeries(result, includeValues, includeStats);
        }

        [OperationContract]
        [WebInvoke(Method="PUT",UriTemplate = "/functions/{functionName}",RequestFormat = WebMessageFormat.Json)]
        public void SetFunction(string functionName, FunctionValue value)
        {
            Log(String.Format("Updating function {0}", functionName));
            functionName = "$" + functionName;
            var function = Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Functions, f => f.Name == functionName);
            if (function == null)
            {
                function = Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Functions, f => f.FullName == functionName);
            }
            if (function != null)
            {
                Log(String.Format("Setting ${0}={1}", functionName, value.Expression));
                function.Expression = value.Expression;
            }
            else
            {
                Log(String.Format("Function not found {0}", functionName));
                Log("Available Functions:");
                foreach (var fn in Scenario.Network.FunctionManager.Functions)
                {
                    Log(String.Format("Name={0} / FullName = {1}", fn.Name, fn.FullName));
                }
            }
        }

        /// <summary>
        /// POST /functions/evaluate: evaluate a batch of expressions in-process against the loaded
        /// scenario, without adding anything to its FunctionManager. Request-level problems answer
        /// 409 (no scenario, or a run claimed or in progress via Veneer) or 400 (over the item cap, malformed); every
        /// per-item problem is an error on that item and never fails the batch.
        /// </summary>
        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = "/functions/evaluate", RequestFormat = WebMessageFormat.Json, ResponseFormat = WebMessageFormat.Json)]
        [FaultContract(typeof(SimulationFault))]
        public EvaluateResponse EvaluateFunctions(EvaluateRequest request)
        {
            if (Scenario == null)
                throw Fault(HttpStatusCode.Conflict, new InvalidOperationException("No scenario is loaded."));
            string problem;
            var parsed = EvaluateRequestValidation.Parse(request, out problem);
            if (parsed == null)
                throw Fault(HttpStatusCode.BadRequest, new ArgumentException(problem));
            Log("Evaluating " + parsed.Count + " expression(s)");
            lock (_runLock)
            {
                // TriggerRun sets _currentScenarioInvoker under _runLock BEFORE it starts the run
                // (outside the lock) and nulls it under _runLock in its finally, so non-null means a
                // run is claimed or in progress — including the gap before IsRunning turns true,
                // while the run parameters (TimeStep among them) are being applied. Holding
                // _runLock for the whole batch keeps TriggerRun from claiming a run mid-batch; it
                // also delays TriggerRun, GetRunStatus and CancelRun (they take the same lock),
                // which is acceptable because batches are short. A run started from the Source GUI
                // (not via Veneer) never sets _currentScenarioInvoker and is not detected here. A
                // pending restore is a Veneer run still executing after its claim was released;
                // TriggerRun refuses during it too.
                if (_currentScenarioInvoker != null || ScenarioInvoker.IsRestorePending)
                    throw Fault(HttpStatusCode.Conflict, new InvalidOperationException("A simulation is running; evaluate after it finishes."));
                var evaluator = new TransientFunctionEvaluator(Scenario,
                    msg => Log(msg, msg.StartsWith("WARNING", StringComparison.Ordinal) ? LogLevel.Warning : LogLevel.Info));
                var response = new EvaluateResponse();
                try
                {
                    var timeStep = evaluator.EvaluationTimeStep();
                    foreach (var pair in parsed)
                        response.Results.Add(evaluator.Evaluate(pair.Item, pair.Date, timeStep));
                }
                finally
                {
                    // Runs even if an item throws out of Evaluate and abandons the batch mid-way.
                    // Both log their own warnings; do not log again here. Each is guarded so a
                    // throw (e.g. the GUI mutating a collection mid-snapshot) neither skips the
                    // other nor replaces the batch's results. Best effort: a re-add to a shared set
                    // that lands after the settle window AND after this sweep stays registered on
                    // the real entity until the NEXT batch's SweepStrays; this batch does not
                    // clean it up.
                    try { evaluator.SettlePending(); }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        Log("WARNING: evaluate settle failed: " + e.GetBaseException().Message, LogLevel.Warning);
                    }
                    try { evaluator.SweepStrays(); }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        Log("WARNING: evaluate sweep failed: " + e.GetBaseException().Message, LogLevel.Warning);
                    }
                }
                return response;
            }
        }

        private static WebFaultException<SimulationFault> Fault(HttpStatusCode status, Exception cause) =>
            new WebFaultException<SimulationFault>(new SimulationFault(cause), status);

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/functions", ResponseFormat = WebMessageFormat.Json)]
        public FunctionValue[] GetFunctionList()
        {
            Log("Requested function list");
            FunctionValue[] result = new FunctionValue[Scenario.Network.FunctionManager.Functions.Count];
            for (var i = 0; i < result.Length; i++)
            {
                Function fn = Scenario.Network.FunctionManager.Functions[i];
                FunctionValue fv = new FunctionValue();
                fv.Name = fn.Name;
                fv.Expression = fn.Expression;
                fv.FullName = fn.FullName;
                fv.Units = fn.ResultUnit.SIUnits;
                fv.InitialValue = fn.InitialValue;
                // Additive (SIFT A2): expose the function's time of evaluation as the flags-enum
                // comma form. Read defensively via reflection because EvaluationTimes is absent on
                // older Source versions this (legacy/WCF) branch also builds against.
                fv.TimeOfEvaluation = ReflectString(fn, "EvaluationTimes");
                result[i] = fv;
            }
            return result;
        }

        // Returns the string form of the first present property among `names`, else null.
        // Lets us expose version-dependent members (e.g. a function's EvaluationTimes) without a
        // hard compile-time dependency on properties that older Source versions do not have.
        private static string ReflectString(object target, params string[] names)
        {
            if (target == null) return null;
            Type type = target.GetType();
            foreach (string name in names)
            {
                var prop = type.GetProperty(name);
                if (prop != null)
                {
                    object val = prop.GetValue(target, null);
                    return val?.ToString();
                }
            }
            return null;
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/variables", ResponseFormat = WebMessageFormat.Json)]
        public VariableSummary[] GetInputList()
        {
            Log("Requested Variable List");
            VariableSummary[] result = new VariableSummary[Scenario.Network.FunctionManager.Variables.Count];
            for (var i = 0; i < result.Length; i++)
                result[i] = new VariableSummary(Scenario.Network.FunctionManager.Variables[i],Scenario);
            return result;
        }

        [OperationContract]
        [WebInvoke(Method="GET",UriTemplate="/variables/{variableName}",ResponseFormat=WebMessageFormat.Json)]
        public VariableSummary GetInput(string variableName)
        {
            Log("Requested Variable : " + variableName);
            return new VariableSummary(Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Variables, v => v.FullName == ("$" + variableName)), Scenario);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/variables/{variableName}/TimeSeries", ResponseFormat = WebMessageFormat.Json)]
        public SimpleTimeSeries GetInputTimeSeries(string variableName)
        {
            Log(String.Format("Requested time series for {0}", variableName));
            return (new VariableSummary(Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Variables, v => v.FullName == ("$" + variableName)), Scenario)).TimeSeriesData;
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = "/variables/{variableName}/TimeSeries",
            RequestFormat = WebMessageFormat.Json)]
        public void ChangeInputTimeSeries(string variableName, SimpleTimeSeries newTimeSeries)
        {
            Log(String.Format("Updating time series for {0}", variableName));
            VariableSummary summ =
                new VariableSummary(
                    Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Variables, v => v.FullName == ("$" + variableName)),
                    Scenario);
            summ.UpdateTimeSeries(newTimeSeries);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/variables/{variableName}/Piecewise", ResponseFormat = WebMessageFormat.Json)]
        public SimplePiecewise GetPiecewiseLinear(string variableName)
        {
            Log(String.Format("Requested piecewise linear function for {0}", variableName));
            return (new VariableSummary(Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Variables, v => v.FullName == ("$" + variableName)), Scenario)).PiecewiseFunctionData;
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = "/variables/{variableName}/Piecewise",
            RequestFormat = WebMessageFormat.Json)]
        public void ChangePiecewiseLinear(string variableName, SimplePiecewise newPiecewise)
        {
            Log(String.Format("Updating  piecewise linear function for {0}", variableName));
            VariableSummary summ =
                new VariableSummary(
                    Enumerable.FirstOrDefault(Scenario.Network.FunctionManager.Variables, v => v.FullName == ("$" + variableName)),
                    Scenario);
            summ.UpdatePiecewise(newPiecewise);
        }

        [OperationContract]
        [WebInvoke(Method="GET",UriTemplate=UriTemplates.InputSets,ResponseFormat = WebMessageFormat.Json)]
        public InputSetSummary[] GetInputSets()
        {
            Log("Requested input sets");
            var sets = new InputSets(Scenario);
            InputSetSummary[] result = new InputSetSummary[sets.All.Count];
            for (int i=  0; i < result.Length;i++)
            {
                var inputSet = sets.All[i];
                result[i] = new InputSetSummary
                {
                    URL = String.Format("{0}/{1}",UriTemplates.InputSets,URLSafeString(inputSet.Name)),
                    Name = inputSet.Name,
                    Configuration = sets.Instructions(inputSet),
                    HierarchicalName = inputSet.HierarchicalName
                };

                string fn = sets.Filename(inputSet);

                if (!String.IsNullOrEmpty(fn))
                {
                    result[i].Filename = fn;
                    result[i].ReloadOnRun = sets.ReloadOnRun(inputSet);
                    result[i].RelativePath = sets.RelativePath(inputSet);
                }
            }
            return result;
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = UriTemplates.InputSets, RequestFormat = WebMessageFormat.Json)]
        public void CreateInputSet(InputSetSummary newInputSet)
        {
            Log("Creating new Input Set: " + newInputSet.Name);

            var sets = new InputSets(Scenario);
            sets.Create(newInputSet);
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = UriTemplates.InputSet, RequestFormat = WebMessageFormat.Json)]
        public void UpdateInputSet(string inputSetName, InputSetSummary summary)
        {
            Log("Updating Input Set Commands for " + inputSetName);
            var sets = new InputSets(Scenario);
            InputSet set = sets.Find(inputSetName);
            sets.UpdateInstructions(set, summary.Configuration);
        }

        [OperationContract]
        [WebInvoke(Method = "DELETE", UriTemplate = UriTemplates.InputSet)]
        public void DeleteInputSet(string inputSetName)
        {
            Log("Deleting Input Set: " + inputSetName);
            var sets = new InputSets(Scenario);
            sets.Delete(inputSetName);
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = UriTemplates.RunInputSet,RequestFormat = WebMessageFormat.Json)]
        public void RunInputSet(string inputSetName,string action)
        {
            if (action != "run")
            {
                throw new InvalidOperationException("Cannot perform action " + action + " on input sets");
            }
            Log("Applying inout set " + inputSetName);
            var sets = new InputSets(Scenario);
            sets.Run(inputSetName);
        }

        /// <summary>
        /// GET /recorderSets: the recorder sets the scenario defines and the ones its current
        /// configuration selects. 404 with a null body when no scenario is loaded; empty arrays when
        /// the scenario has no RecorderSetManager.
        /// </summary>
        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.RecorderSets, ResponseFormat = WebMessageFormat.Json)]
        public RecorderSetsSummary GetRecorderSets()
        {
            Log("Requested recorder sets");
            if (Scenario == null)
            {
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.NotFound;
                return null;
            }

            // GetPluginModel returns null when the manager is absent and never creates it. Reading
            // SelectedRecorderSets does create it, so the selection is read only when it exists.
            var manager = Scenario.GetPluginModel<RecorderSetManager>();
            if (manager == null)
                return new RecorderSetsSummary { Sets = new string[0], Selected = new string[0] };

            // Reading SelectedRecorderSets while it is empty adds the Current Recorder Tree to it,
            // so an empty selection is reported as ["Current Recorder Tree"]. Both mean the tree
            // governs recording. PersistedSelectedRecorderSets is never read: its getter rewrites
            // the persisted collection.
            var configuration = Scenario.CurrentRiverSystemConfiguration;
            var summary = new RecorderSetsSummary();
            // On the GUI thread when hosted in the GUI, and under the lock a run changes and
            // restores the selection under: see ScenarioInvoker.OnGuiThread.
            ScenarioInvoker.OnGuiThread(RunningInGUI, () =>
            {
                lock (ScenarioInvoker.SelectionLock)
                {
                    summary.Sets = manager.Sets.Select(set => set.Name).ToArray();
                    summary.Selected = configuration == null
                        ? new string[0]
                        : configuration.SelectedRecorderSets.Select(set => set.Name).ToArray();
                }
            });
            return summary;
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = "/recorders", RequestFormat = WebMessageFormat.Json)]
        public void UpdateRecorders(RecordingInstructions ri)
        {

            Log("Updating recorders");
            ProjectViewTable table = Scenario.ProjectViewTable();

            foreach (string s in ri.RecordNone)
            {
                Log("OFF: " + s);
                SwitchRecording(ri.Parse(s), false);
            }
            foreach (string s in ri.RecordAll)
            {
                Log("ON: " + s);
                SwitchRecording(ri.Parse(s), true);
            }
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.DataSources,ResponseFormat = WebMessageFormat.Json)]
        public SimpleDataGroupItem[] GetDataSources()
        {
            Log("Data sources");
            var dm = Scenario.Network.DataManager;
            return dm.DataGroups.Select(dg => new SimpleDataGroupItem(dg)).ToArray();
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.DataSourceGroup, ResponseFormat = WebMessageFormat.Json)]
        public SimpleDataGroupItem GetDataSource(string dataSourceGroup)
        {
            Log("Data source: " + dataSourceGroup);
            return GetSimpleDataSourceInternal(dataSourceGroup, false);
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = UriTemplates.DataSources, RequestFormat = WebMessageFormat.Json, ResponseFormat = WebMessageFormat.Json)]
        [FaultContract(typeof(SimulationFault))]
        /// <summary>
        /// Create a data source, replacing any already of its name, and return it (as a summary),
        /// under the name Source gave it - see SimpleDataGroupItem.KeptName.
        /// </summary>
        public SimpleDataGroupItem CreateDataSource(SimpleDataGroupItem newItem)
        {
            return AsDataSourceFault(() =>
                new SimpleDataGroupItem(newItem.CreateInScenario(Scenario, ChangeDataGroups,
                                                                 warning => Log(warning, LogLevel.Warning)),
                                        summary: true));
        }

        /// <summary>
        /// Run a data source request, reporting a failure as a SimulationFault (a JSON body with
        /// the message and stack trace), rather than the bare HTML error page the host would
        /// otherwise send, which tells a client nothing. A request that is itself invalid is a
        /// 400; anything else a 500.
        /// </summary>
        private T AsDataSourceFault<T>(Func<T> request)
        {
            try
            {
                return request();
            }
            catch (WebFaultException<SimulationFault>)
            {
                throw;
            }
            catch (ArgumentException e)
            {
                Log("Data source request refused: " + e.Message, LogLevel.Warning);
                throw Fault(HttpStatusCode.BadRequest, e);
            }
            catch (Exception e)
            {
                Log("Data source request failed: " + e.Message, LogLevel.Error);
                throw Fault(HttpStatusCode.InternalServerError, e);
            }
        }

        private void AsDataSourceFault(Action request)
        {
            AsDataSourceFault<object>(() => { request(); return null; });
        }

        /// <summary>
        /// Run a change the Source GUI observes - adding or removing a data source, say - on its UI
        /// thread when hosted there. See GuiThread.
        /// </summary>
        private void OnGuiThread(Action change)
        {
            GuiThread.Run(RunningInGUI, change);
        }

        /// <summary>
        /// Run a change to the scenario's data sources on the GUI's UI thread (see OnGuiThread),
        /// then, if it removed any, rebuild the GUI's data sources panels, which would otherwise
        /// keep entries for the removed data sources (see DataSourcesTree). VeneerCmd has no
        /// panels, and none are looked for.
        /// </summary>
        private void ChangeDataGroups(Action change)
        {
            Action<string> warn = warning => Log(warning, LogLevel.Warning);
            Action refresh = null;
            if (RunningInGUI)
                refresh = () => DataSourcesTree.RebindPanels(warn);
            OnGuiThread(() => DataSourcesTree.ChangeThenRefreshIfRemoved(
                Scenario.Network.DataManager, change, refresh, warn));
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = UriTemplates.DataSourceGroup, ResponseFormat = WebMessageFormat.Json)]
        [FaultContract(typeof(SimulationFault))]
        public SimpleDataGroupItem UpdateDataSource(string dataSourceGroup, SimpleDataGroupItem newItem)
        {
            newItem.Name = dataSourceGroup;
            return this.CreateDataSource(newItem);
        }

        private DataGroupItem FindDataGroup(string dataSourceGroup)
        {
            dataSourceGroup = dataSourceGroup.Replace("%25", "%").Replace("%2F","/");
            var dm = Scenario.Network.DataManager;

            var res =
                Enumerable.FirstOrDefault(dm.DataGroups, ds => SimpleDataGroupItem.MakeID(ds) == (UriTemplates.DataSources + "/" + dataSourceGroup));
            if (res == null)
                ResourceNotFound();
            return res;
        }

        private SimpleDataGroupItem GetSimpleDataSourceInternal(string dataSourceGroup, bool summary)
        {
            var res = FindDataGroup(dataSourceGroup);
            if (res == null)
                return null;

            return new SimpleDataGroupItem(res, summary);
        }

        // The endpoints that return part of a data source find that part on the Source objects
        // and convert only it. Converting the whole data source first (as they once did) costs
        // a pass over every time series in the data source on every request: hours, for a
        // client fetching a few thousand series one at a time.

        private InputSetItem FindInputSetItem(string dataSourceGroup, string inputSet)
        {
            var grp = FindDataGroup(dataSourceGroup);
            if (grp == null)
                return null;

            var result = Enumerable.FirstOrDefault(grp.InputSetItems, isi => SimpleDataItem.MatchInputSet(isi, inputSet));
            if (result == null)
                ResourceNotFound();
            return result;
        }

        [OperationContract]
        [WebInvoke(Method = "DELETE", UriTemplate = UriTemplates.DataSourceGroup, ResponseFormat = WebMessageFormat.Json
         )]
        [FaultContract(typeof(SimulationFault))]
        public void DeleteDataSource(string dataSourceGroup)
        {
            var dm = Scenario.Network.DataManager;
            var existing = Enumerable.FirstOrDefault(dm.DataGroups, ds => ds.Name == dataSourceGroup);
            if (existing == null)
            {
                ResourceNotFound();
                return;
            }
            AsDataSourceFault(() => ChangeDataGroups(() => dm.RemoveGroup(existing)));
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.DataGroupItem, ResponseFormat = WebMessageFormat.Json)]
        public SimpleDataItem GetDataGroupItem(string dataSourceGroup,string inputSet)
        {
            var isi = FindInputSetItem(dataSourceGroup, inputSet);
            if (isi == null)
                return null;

            return new SimpleDataItem(isi, false);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.DataGroupMultipleItemDetails, ResponseFormat = WebMessageFormat.Json)]
        public SimpleDataDetails[] GetMultipleDataGroupItemDetails(string dataSourceGroup, string name)
        {
            var grp = FindDataGroup(dataSourceGroup);
            if (grp == null)
                return null;

            List<SimpleDataDetails> result = new List<SimpleDataDetails>();
            foreach (var isi in grp.InputSetItems)
            {
                var candidates = SimpleDataItem.DataItems(isi)
                    .Select(d => new { Item = d, SafeName = URLSafeString(SimpleDataDetails.DetailName(d)) })
                    .ToArray();
                var match = Enumerable.FirstOrDefault(candidates, c => c.SafeName == name) ??
                            Enumerable.FirstOrDefault(candidates, c => Regex.IsMatch(c.SafeName, name));
                if (match != null)
                {
                    // Full (not summary, not slim) time series: what Expand() gave the summary these were once built from
                    var details = new SimpleDataDetails(match.Item, false);
                    details.Name = isi.Name + "/" + details.Name;
                    result.Add(details);
                }
            }

            if(result.Count==0)
                ResourceNotFound();
            return result.ToArray();
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.DataGroupItemDetails, ResponseFormat = WebMessageFormat.Json)]
        public SimpleDataDetails GetDataGroupItemDetails(string dataSourceGroup, string inputSet,string item)
        {
            var isi = FindInputSetItem(dataSourceGroup, inputSet);
            if (isi == null)
                return null;

            var match = Enumerable.FirstOrDefault(SimpleDataItem.DataItems(isi),
                d => URLSafeString(SimpleDataDetails.DetailName(d)) == item);
            if (match == null)
            {
                ResourceNotFound();
                return null;
            }
            return new SimpleDataDetails(match, false, SimpleDataItem.UsesSlimTimeSeries(isi));
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = "/ironpython",
            RequestFormat = WebMessageFormat.Json, ResponseFormat = WebMessageFormat.Json)]
        public IronPythonResponse RunIronPython(IronPythonScript script)
        {
            if (!AllowScript)
            {
                Log(String.Format("Attempt to run IronPython script, but AllowScript=false. Script:\n{0}", script.Script));
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.Forbidden;
                return null;
            }
            Log(String.Format("Running IronyPython script:\n{0}",(script.Script.Length>80)?(script.Script.Substring(0,75)+"..."):script.Script));
            return runIronPythonWithScenario(script);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = "/fail", ResponseFormat = WebMessageFormat.Json)]
        public int Fail()
        {
            throw new ApplicationException("This endpoint triggers a failure");
        }

        private IronPythonResponse runIronPythonWithScenario(IronPythonScript script)
        {
            scriptRunner.Scenario = Scenario;
            scriptRunner.ProjectHandler = ProjectHandler;
            return scriptRunner.Run(script);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.ScenarioTablesIndex,
            ResponseFormat = WebMessageFormat.Json)]
        public ModelTableIndex ModelTableIndex()
        {
            return ModelTabulator.Index();
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.ScenarioTables,
             ResponseFormat = WebMessageFormat.Json)]
        public DataTable ModelTable(string table)
        {
            Log(String.Format("Requested {0} table", table));
            if (!ModelTabulator.Functions.ContainsKey(table))
            {
                Log(String.Format("Unknown table: {0}", table));
                WebOperationContext.Current.OutgoingResponse.StatusCode = HttpStatusCode.NotFound;
                return null;
            }
            return ModelTabulator.Functions[table](Scenario);
        }

        [OperationContract]
        [WebInvoke(Method = "GET", UriTemplate = UriTemplates.Configuration, ResponseFormat = WebMessageFormat.Json)]
        public string[] GetConfiguration(string element)
        {
            var table = Scenario.ProjectViewTable();
            element = element.ToLower();
            if (element == "networkelement")
            {

                return Enumerable.ToHashSet(table.Select(row => row.NetworkElementName)).ToArray();
            }

            if (element == "recordingelement")
            {
                return Enumerable.ToHashSet(table.Select(row => row.ElementName)).ToArray();
            }

            return new string[0];
        }

        [OperationContract]
        [WebInvoke(Method = "PUT", UriTemplate = UriTemplates.Projection, ResponseFormat = WebMessageFormat.Json)]
        public void AssignProjection(ProjectionInfo p)
        {
            p.AssignTo(Scenario);
        }

        [OperationContract]
        [WebInvoke(Method = "POST", UriTemplate = UriTemplates.CustomEndPoint, ResponseFormat = WebMessageFormat.Json)]
        public IronPythonResponse RunCustomEndPoint(string action, string[] parameters)
        {
            var custom = CustomEndPoints.FirstOrDefault(ep => ep.endpoint == action);
            if (custom == null)
            {
                return null;
            }

            return runIronPythonWithScenario(new IronPythonScript{Script= custom.GetScript(parameters)});
        }

        public void RegisterEndPoint(CustomEndPoint ep)
        {
            CustomEndPoints.Add(ep);
        }

        private List<CustomEndPoint> CustomEndPoints = new List<CustomEndPoint>();

        private void SwitchRecording(TimeSeriesLink query, bool record)
        {
            Dictionary<ProjectViewRow.RecorderFields, object> constraint = new Dictionary<ProjectViewRow.RecorderFields, object>();

            if (query.NetworkElement.Length > 0)
            {
                constraint[ProjectViewRow.RecorderFields.NetworkElementName] = query.NetworkElement;
            }

            if (query.RecordingElement.Length > 0)
            {
                constraint[ProjectViewRow.RecorderFields.ElementName] = query.RecordingElement;
            }

            if (!string.IsNullOrEmpty(query.FunctionalUnit))
            {
                constraint[ProjectViewRow.RecorderFields.WaterFeatureType] = query.FunctionalUnit;
            }

            var table = Scenario.ProjectViewTable();
            var rows = table.Select(constraint);
            var state = record ? RecordingStates.RecordAll : RecordingStates.RecordNone;
            foreach (var row in rows)
            {
#if BEFORE_RECORDING_ATTRIBUTES_REFACTOR
                foreach (var recordable in row.ElementRecorder.RecordableAttributes)
                {
                    if ((query.RecordingVariable.Length == 0) ||
                        (recordable.FullKeyString.IndexOf(query.RecordingVariable, StringComparison.Ordinal) >= 0))
                    {
                        row.ElementRecorder.SetRecordingState(recordable.KeyString, recordable.KeyObject, state);
                    }

                }
#else
                foreach (var recordable in row.ElementRecorder.RecordableItems)
                {
                    var recordableItemDisplayString =
                        RecordableItemTransitionUtil.GetLegacyKeyString(recordable);
                    if ((query.RecordingVariable.Length == 0) ||
                        (recordableItemDisplayString.IndexOf(query.RecordingVariable, StringComparison.Ordinal) >= 0))
                    {
                        row.ElementRecorder.SetRecordingState(recordable.Key, recordable.KeyObject, state);
                    }
                }
#endif
            }
        }

        internal TimeSeries AggregateTimeSeries(TimeSeries result, string aggregation, string aggregationFunction)
        {
            if (result == null)
                return null;
            // An empty series (a window that misses it) has nothing to aggregate: return it as it is.
            if (result.Count == 0)
                return result;
            aggregation = aggregation.ToLower();
            var origUnits = result.units;

            string name = result.name;
            TimeStep newTimeStep = GetTimeStep(aggregation,result.timeStep);

            var groups = result.GroupByTimeStep(newTimeStep);
            Tuple<DateTime, double>[] entries;
            if (aggregationFunction == "sum")
            {
                entries = groups.Select(ts => new Tuple<DateTime, double>(ts.timeForItem(0), ts.Sum())).ToArray();
            }
            else
            {
                entries = groups.Select(ts => new Tuple<DateTime, double>(ts.timeForItem(0), ts.average())).ToArray();
            }

            var dates = entries.Select(v => v.Item1).ToArray();
            var values = entries.Select(v => v.Item2).ToArray();

            result = new TimeSeries(dates[0], newTimeStep, values);

            //if (aggregation == "monthly")
            //    result = result.toMonthly();

            //if (aggregation == "annual")
            //    result = result.toAnnual();
            result.name = name;
            if (origUnits != null)
                result.units = origUnits;
            return result;
        }

        private TimeStep GetTimeStep(string aggregation,TimeStep fallback)
        {
            switch (aggregation)
            {
                case "annual":return TimeStep.Annual;
                case "month": return TimeStep.Monthly;
                case "day": return TimeStep.Daily;
            }

            return fallback;
        }

        private SimpleTimeSeries SimpleTimeSeries(TimeSeries result, bool includeStats = true)
        {
            //WebOperationContext.Current.OutgoingResponse.Headers.Add("Access-Control-Allow-Origin", "*");
            return (result == null) ? TimeSeriesNotFound() : new SimpleTimeSeries(result, includeStats);
        }

        private Tuple<TimeSeriesLink,TimeSeries>[] MatchTimeSeries(string runId, string networkElement, string recordingElement, string variable,
            MatchTimings timings = null)
        {
            List<Tuple<TimeSeriesLink, TimeSeries>> result = new List<Tuple<TimeSeriesLink, TimeSeries>>();
            Run[] runs = RunsForId(runId);
            if (runs[0] == null) return result.ToArray();
            IEnumerable<Tuple<int,ProjectViewRow>> rows =
                runs.SelectMany(run=>run.RunParameters.Where(
                    r => MatchesElements(r, networkElement, recordingElement)).Select(row=>new Tuple<int,ProjectViewRow>(run.RunNumber,row)));

//            if (row == null) return null;

            timings?.Rows.Start();
            var matchingRows = rows.ToList();
            timings?.Rows.Stop();

            foreach (Tuple<int, ProjectViewRow> entry in matchingRows)
            {
                var row = entry.Item2;
                var runNumber = entry.Item1;
                timings?.Lookup.Start();
#if BEFORE_RECORDING_ATTRIBUTES_REFACTOR
                var matches = row.ElementRecorder.GetResultList().Where(er=>MatchesVariable(row,er,variable)).ToList();
#else
                var matches = row.ElementRecorder.GetResultsLookup().Where(er => MatchesVariable(row, er, variable)).ToList();
#endif
                timings?.Lookup.Stop();
                timings?.Links.Start();
                result.AddRange(matches.Select(er =>
                    new Tuple<TimeSeriesLink, TimeSeries>(RunSummary.BuildLink(er.Value,row,er.Key,runNumber),er.Value)));
                timings?.Links.Stop();
            }
            return result.ToArray();
            //return row.ElementRecorder.GetResultList().FirstOrDefault(er =>
            //    (URLSafeString(er.Key.KeyString) == URLSafeString(variable))||
            //    ((er.Key.KeyString=="")&&(row.ElementName==variable))).Value;
        }

#if BEFORE_RECORDING_ATTRIBUTES_REFACTOR
        private bool MatchesVariable(ProjectViewRow row, KeyValuePair<AttributeRecordingState, TimeSeries> er, string variable)
#else
        private bool MatchesVariable(ProjectViewRow row, KeyValuePair<RecordableItem, TimeSeries> er, string variable)
#endif
        {
            if (variable == UriTemplates.MatchAll) return true;

#if BEFORE_RECORDING_ATTRIBUTES_REFACTOR
            return (URLSafeString(er.Key.KeyString) == URLSafeString(variable)) ||
                (string.IsNullOrEmpty(er.Key.KeyString) && (row.ElementName == variable));
#else
            var recordableItemDisplayName = RecordableItemTransitionUtil.GetLegacyKeyString(er.Key);

            return (URLSafeString(recordableItemDisplayName) == URLSafeString(variable)) ||
                    (string.IsNullOrEmpty(recordableItemDisplayName) && (row.ElementName == variable));
#endif
        }

        private SimpleTimeSeries TimeSeriesNotFound()
        {
            ResourceNotFound();
            return null;
        }

        private static void ResourceNotFound()
        {
            WebOperationContext ctx = WebOperationContext.Current;
            ctx.OutgoingResponse.StatusCode = System.Net.HttpStatusCode.NotFound;
        }

        private static bool MatchesElements(ProjectViewRow row, string networkElement, string recordingElement)
        {
            string functionalUnit;
            bool haveFU = UriTemplates.TryExtractFunctionalUnit(networkElement, out networkElement, out functionalUnit);
            bool matchesNetworkElement = (networkElement == UriTemplates.MatchAll) ||
                                         (URLSafeString(row.NetworkElementName) == URLSafeString(networkElement));
            bool satisfiesFU = !haveFU || (URLSafeString(row.WaterFeatureType) == URLSafeString(functionalUnit));
            bool matchesRecordingElement = (recordingElement == UriTemplates.MatchAll) ||
                                           (URLSafeString(row.ElementName) == URLSafeString(recordingElement));

            return matchesNetworkElement && matchesRecordingElement && satisfiesFU;
        }

        public static string URLSafeString(string src)
        {
            if (src == null) return "";
            return src.Replace("#","").Replace("/","%2F").Replace(":","");
        }

        protected void Log(string query, LogLevel level = LogLevel.Info)
        {
            if (_sharedLogGenerator != null)
                _sharedLogGenerator(this, query, level);
        }
    }
}
