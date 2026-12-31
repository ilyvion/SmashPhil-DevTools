using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using DevTools.Testing;
using UnityEngine;
using Verse;

namespace DevTools;

internal static class CommandRunner
{
  internal const int NothingToRunExitCode = 2;

  internal const string FailFastArg = "--fail-fast";

  private const string RunPlanArg = "--test-plan";

  /// <summary>
  /// Reads the command line. Each argument that names a kind of test starts a run, and the filters after it are that
  /// run's. Filters before the first such argument are the first run's. Without such an argument, the unit tests run.
  /// </summary>
  internal static Result Parse(string[] args)
  {
    const string PackageIdArg = "--pid";

    const string RunTestsArg = "--test";
    const string FilterArg = "--filter";
    const string WhereArg = "--where";

    const string RunListArg = "--test-file";
    const string SmokeTestArg = "--smoke-test";

    const string RunTestsShort = "-t";
    const string WhereShort = "-w";
    const string RunPlanShort = "-p";
    const string SmokeTestShort = "-s";

    const string ExitAtEndArg = "--exit";
    const string ExitAtEndShort = "-e";
    const string PortArg = "--port";
    const string SessionArg = "--session";

    // Waylith
    const string NoWindow = "-NoWindow";
    const string Headless = "-Headless";

    // Set by TestProcess on children it spawns for a test plan, to identify the child among siblings.
    const string ChildIndexArg = "--child-index";

    Result result = new();
    Run run = new();
    result.Runs.Add(run);
    bool anyStarted = false;
    for (int i = 0; i < args.Length; i++)
    {
      string arg = args[i];
      switch (arg)
      {
        case PackageIdArg:
          if (i + 1 < args.Length)
            result.packageId = args[++i];
          break;
        case RunTestsArg or RunTestsShort:
          StartRun(ManagerType.Unit);
          break;
        case SmokeTestArg or SmokeTestShort:
          StartRun(ManagerType.Smoke);
          break;
        case RunPlanArg or RunPlanShort:
          StartRun(ManagerType.Plan);
          if (i + 1 < args.Length)
            run.TestPlan = args[++i];
          break;
        case RunListArg:
          if (i + 1 < args.Length)
            run.TestListFile = args[++i];
          break;
        case WhereArg or WhereShort or FilterArg:
          if (i + 1 < args.Length)
            run.Expression = args[++i];
          break;
        case ExitAtEndArg or ExitAtEndShort:
          result.exitOnFinish = true;
          break;
        case FailFastArg:
          result.failFast = true;
          break;
        case ChildIndexArg:
          if (i + 1 < args.Length)
            result.childIndex = int.Parse(args[++i]);
          break;
        case NoWindow:
          result.hideWindow = true;
          result.exitOnFinish = true;
          break;
        case Headless:
          result.headless = true;
          break;
        case PortArg:
          string portStr = args[++i];
          if (!int.TryParse(portStr, out int port))
          {
            Console.Error.WriteLine($"Unable to parse port {portStr}");
          }
          else
          {
            result.port = port;
          }
          break;
        case SessionArg:
          result.sessionId = args[++i];
          break;
      }
    }
    return result;

    void StartRun(ManagerType type)
    {
      if (anyStarted)
      {
        run = new Run();
        result.Runs.Add(run);
      }
      anyStarted = true;
      run.Type = type;
    }
  }

  /// <summary>
  /// Starts the runs that the command line asks for, in its order. If one of them is impossible, none is started.
  /// </summary>
  public static Result ExecuteCommandLineArgs(ModContentPack mod)
  {
    Result result = Parse(Environment.GetCommandLineArgs());
    if (result.packageId == null)
      return null;

    if (!result.packageId.EqualsIgnoreCase(mod.PackageIdPlayerFacing))
      return result;

    result.mod = mod;
    if (FindRepeatedPlan(result.Runs) is { } repeatedPlanError)
    {
      NothingToRun(result, repeatedPlanError);
      return result;
    }
    TestRunSequence sequence = new(result.exitOnFinish, result.failFast);
    foreach (Run run in result.Runs)
    {
      if (!TryAddRun(sequence, mod, run, out string error))
      {
        NothingToRun(result, error);
        return result;
      }
    }
    if (result.port != null && !result.sessionId.NullOrEmpty())
    {
      sequence.AddTcpConnection(result.port.Value, result.sessionId);
    }
    sequence.Start();
    return result;
  }

  /// <summary>
  /// The error for the first test plan whose child processes would overwrite the logs of an earlier run's, or null. The
  /// logs are named after the plan, so this is the same plan again, or one whose name gives the same file name.
  /// </summary>
  internal static string FindRepeatedPlan(IEnumerable<Run> runs)
  {
    // Ignores case like TestPlanManager.FindPlan and some file systems.
    Dictionary<string, string> plansByLog = new(StringComparer.OrdinalIgnoreCase);
    foreach (string plan in runs.Select(run => run.TestPlan).Where(plan => plan != null))
    {
      string log = TestProcess.GetLogSuffix(plan, 0, includePlan: true);
      if (plansByLog.TryGetValue(log, out string earlierPlan))
      {
        return earlierPlan.EqualsIgnoreCase(plan)
          ? $"Test plan {plan} is given more than once."
          : $"Test plans {earlierPlan} and {plan} can't run in the same launch, since their child logs have the same name.";
      }
      plansByLog.Add(log, plan);
    }
    return null;
  }

  private static bool TryAddRun(TestRunSequence sequence, ModContentPack mod, Run run, out string error)
  {
    error = null;
    ITestManager testManager = run.Type switch
    {
      ManagerType.Unit => DevHarmony.GetDevTool<TestFixtureManager>(mod),
      ManagerType.Smoke => DevHarmony.GetDevTool<SmokeTestManager>(mod),
      ManagerType.Plan => DevHarmony.GetDevTool<TestPlanManager>(mod),
      _ => throw new NotImplementedException(run.Type.ToString())
    };
    string description = run.Type switch
    {
      ManagerType.Smoke => "smoke tests",
      ManagerType.Plan => "test plans",
      _ => "unit tests"
    };
    if (testManager == null)
    {
      error = $"{mod.PackageIdPlayerFacing} has no {description}.";
      return false;
    }

    TestRunner testRunner = new(testManager);
    if (testManager is TestPlanManager planManager)
    {
      if (run.TestPlan == null)
      {
        error = $"{RunPlanArg} needs the name of a plan.";
        return false;
      }
      if (planManager.FindPlan(run.TestPlan) is not { } plan)
      {
        error = $"{mod.PackageIdPlayerFacing} has no test plan named {run.TestPlan}.";
        return false;
      }
      testRunner.AddFilter(plan.Filter);
      description = $"test plan {plan.name}";
    }
    if (!run.Expression.NullOrEmpty())
    {
      try
      {
        testRunner.AddFilter(new ExpressionFilter(run.Expression).Filter);
      }
      catch (Exception ex)
      {
        error = $"Unable to parse filter {run.Expression}. {ex.Message}";
        return false;
      }
    }
    if (!run.TestListFile.NullOrEmpty())
    {
      try
      {
        testRunner.AddFilter(LoadTestList(run.TestListFile));
      }
      catch (Exception ex)
      {
        error = $"Unable to read test file {run.TestListFile}. {ex.Message}";
        return false;
      }
    }
    if (testManager is { Config: ITestActions testActions })
    {
      testRunner.AddTestActions(testActions);
    }
    // A plan's jobs can run unit tests, whose end line is written to the same log as the plan's own.
    sequence.Add(testRunner, description, run.Type is ManagerType.Plan ? "Test plan" : "Test runner");
    return true;

    static TestFilter LoadTestList(string filePath)
    {
      HashSet<string> names = File.ReadAllLines(filePath).ToHashSet();
      return new TestFilter(NameFilter);

      bool NameFilter(ITestFixture fixture, ITestFunction function)
      {
        return names.Contains(fixture.FullName) || names.Contains(function.FullName);
      }
    }
  }

  public static void NothingToRun(Result result, string reason)
  {
    LogNothingToRun(reason);
    if (result.exitOnFinish)
    {
      Application.Quit(NothingToRunExitCode);
    }
  }

  public static void LogNothingToRun(string reason)
  {
    Log.Error(reason);
    DevLog.Write(reason);
  }

  internal enum ManagerType
  {
    Unit,
    Smoke,
    Plan
  }

  public record Result
  {
    public string packageId;
    public ModContentPack mod;
    public bool hideWindow;
    public bool exitOnFinish;
    public bool failFast;
    public bool headless;
    public int childIndex = -1;

    public int? port;
    public string sessionId;

    public List<Run> Runs { get; } = [];
  }

  /// <summary>
  /// A run that the command line asks for.
  /// </summary>
  public sealed class Run
  {
    public ManagerType Type { get; set; } = ManagerType.Unit;

    public string TestPlan { get; set; }

    public string Expression { get; set; }

    public string TestListFile { get; set; }
  }
}