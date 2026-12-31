using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using UnityEngine;
using UnityEngine.Assertions;
using Verse;

namespace DevTools.Testing;

// Sole test fixture for test plans. It kicks off a process which will load and run the plan's tests
// separately, while this fixture waits for the process to exit.
internal sealed class TestProcess
{
  // Set in the child's environment so it can tell it was started by a test plan.
  internal const string ChildVariable = "DEVTOOLS_TEST_CHILD";

  private const int DefaultTimeOut = 600; // 10 minutes

  // Parent launch arguments that the child must share to use the same save/config/log locations.
  // The log file has the suffix from GetLogSuffix so children don't overwrite each other's log.
  private const string LogFileArg = "-logfile";
  private static readonly string[] InheritedArgs = ["-savedatafolder", LogFileArg];

  // Parent launch flags passed on to the child; an unfocused child window idles instead of running its tests,
  // -NoFileLog keeps the child from writing the game's default Player.log, and without --fail-fast the child
  // would go on after its first failure.
  private static readonly string[] InheritedFlags = ["-NoWindow", "-NoFileLog", CommandRunner.FailFastArg];

  // Without -logfile (RimWorld 1.7 has none), the child's stdout and stderr are written to
  // Player<suffix>.log in the test log folder instead.
  private const string ChildLogFileName = "Player";
  private const string ChildLogFileExt = ".log";
  private static readonly Regex TerminalEscapeCodes = new(@"\x1b\[[0-9;]*[A-Za-z]");

  // Passed to the child so it can identify itself among its siblings, e.g. in its own logging.
  private const string ChildIndexArg = "--child-index";

  private static readonly Regex UnsafeFileNameCharacters = new(@"[^\w.-]");

  private Process process;
  private StreamWriter childLog;
  private readonly object childLogLock = new();
  private bool timedOut;

  public ModContentPack mod;
  public TestPlanJob job;
  public string planName;

  internal static bool IsChild => Environment.GetEnvironmentVariable(ChildVariable) == "1";

  [OneTimeSetUp]
  private void SpawnProcess()
  {
    if (process != null)
      return;

    if (!job.loadWithMods.NullOrEmpty())
    {
      if (!job.loadWithMods.Contains(mod.PackageId) &&
          !job.loadWithMods.Contains(mod.ModMetaData.PackageIdNonUnique.ToLowerInvariant()))
      {
        Test.Fail($"Loading mod list without plan runner {mod.Name} loaded. This is not supported.");
        return;
      }
      ModsConfig.SaveFromList(job.loadWithMods);
    }
#if v1_7
    string fileName = Environment.ProcessPath;
#else
    string fileName = Process.GetCurrentProcess().MainModule?.FileName;
#endif
    if (fileName == null || !File.Exists(fileName))
      throw new InvalidOperationException("No process path available, test process must launch from within RimWorld.");

    StringBuilder claBuilder = new();
    claBuilder.Append($"--pid \"{mod.PackageId}\" -e {ChildIndexArg} {job.childIndex}");
    bool childHasLogFile = ContainsArg(job.commandLineArgs, LogFileArg);
    foreach (string arg in InheritedArgs)
    {
      if (ContainsArg(job.commandLineArgs, arg) || GetParentArgValue(arg) is not { } value)
        continue;

      if (arg == LogFileArg)
      {
        value = Path.Combine(Path.GetDirectoryName(value) ?? "",
          $"{Path.GetFileNameWithoutExtension(value)}{LogSuffix}{Path.GetExtension(value)}");
        childHasLogFile = true;
      }
      // The game only recognizes -savedatafolder in the -name=value form; -logfile takes a separate value.
      claBuilder.Append(arg == LogFileArg ? $" {arg} \"{value}\"" : $" {arg}=\"{value}\"");
    }
    foreach (string flag in FlagsToInherit(job.commandLineArgs, Environment.GetCommandLineArgs()))
    {
      claBuilder.Append($" {flag}");
    }
    if (!job.commandLineArgs.NullOrEmpty())
    {
      claBuilder.Append($" {job.commandLineArgs}");
    }
    // Current running process will have lock on texture cache files, which will throw an error at runtime.
    claBuilder.Append(" -ColdBoot");

    process = new Process();
    process.StartInfo.FileName = fileName;
    process.StartInfo.Arguments = claBuilder.ToString();
    process.StartInfo.UseShellExecute = false;
    process.StartInfo.EnvironmentVariables[ChildVariable] = "1";
    process.StartInfo.CreateNoWindow = false;
    process.StartInfo.WindowStyle = ProcessWindowStyle.Minimized;
    if (!childHasLogFile)
      RedirectOutputToChildLog();
    Assert.IsTrue(process.Start(), "Process was unable to be started.");
    if (childLog != null)
    {
      process.BeginOutputReadLine();
      process.BeginErrorReadLine();
    }
  }

  private string LogSuffix => GetLogSuffix(planName, job.childIndex, DevHarmony.Args is { Runs.Count: > 1 });

  /// <summary>
  /// Suffix for the name of a child's log file. The child index only tells the jobs of one plan apart, so the plan's name
  /// is included when the command line asks for more than one run.
  /// </summary>
  internal static string GetLogSuffix(string planName, int childIndex, bool includePlan)
  {
    string plan = includePlan ? $"-{UnsafeFileNameCharacters.Replace(planName, "_")}" : "";
    return $"{plan}-child{childIndex}";
  }

  private void RedirectOutputToChildLog()
  {
    string folder = (DevHarmony.GetDevTool<TestPlanManager>(mod) as ITestManager)?.Config?.LogConfig?.folder;
    if (folder.NullOrEmpty())
      return;

    string path = Path.Combine(folder, $"{ChildLogFileName}{LogSuffix}{ChildLogFileExt}");
    Directory.CreateDirectory(folder);
    childLog = new StreamWriter(path, append: false) { AutoFlush = true };
    process.StartInfo.RedirectStandardOutput = true;
    process.StartInfo.RedirectStandardError = true;
    process.OutputDataReceived += WriteToChildLog;
    process.ErrorDataReceived += WriteToChildLog;
  }

  private void WriteToChildLog(object sender, DataReceivedEventArgs e)
  {
    if (e.Data == null)
      return;
    lock (childLogLock)
    {
      childLog?.WriteLine(TerminalEscapeCodes.Replace(e.Data, ""));
    }
  }

  private void CloseChildLog()
  {
    lock (childLogLock)
    {
      childLog?.Dispose();
      childLog = null;
    }
  }

  [OneTimeTearDown]
  private void DisposeProcess()
  {
    if (process is { HasExited: false })
    {
      // If process has to be killed on disposal, it's considered a failure. It should've properly terminated
      // at the end of its own test runner.
      Test.Fail("Killing process before it was able to finish.");
      Kill();
    }
    CloseChildLog();
    process?.Dispose();
    process = null;
  }

  [Test, HideInUi]
  private IEnumerator WaitForProcess()
  {
    const float ProcessPollInterval = 1;

    float startTime = Time.realtimeSinceStartup;
    float timeOut = job.timeOut > 0 ? job.timeOut : DefaultTimeOut;

    while (!process.HasExited)
    {
      if (Time.realtimeSinceStartup >= startTime + timeOut)
      {
        timedOut = true;
        break;
      }
      yield return new WaitForSecondsRealtime(ProcessPollInterval);
    }
    if (timedOut || !process.HasExited)
    {
      Test.Fail("Timed Out...");
      Kill();
    }
    if (childLog != null)
    {
      // Waits for the redirected output to be fully read.
      const int OutputDrainTimeOutMs = 10000;
      process.WaitForExit(OutputDrainTimeOutMs);
      CloseChildLog();
    }
    int exitCode = process.ExitCode;
    DevLog.Write($"Finished with exit code {exitCode}");
    Expect.AreEqual(expected: 0, exitCode, $"Process exited with code {exitCode}");
  }

  private static bool ContainsArg(string args, string name)
  {
    return !args.NullOrEmpty() &&
           args.Split(' ').Any(a => IsArg(a, name));
  }

  private static string GetParentArgValue(string name)
  {
    string[] args = Environment.GetCommandLineArgs();
    for (int i = 1; i < args.Length; i++)
    {
      if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
        return i + 1 < args.Length ? args[i + 1] : null;
      if (args[i].StartsWith(name + "=", StringComparison.OrdinalIgnoreCase))
        return args[i].Substring(name.Length + 1);
    }
    return null;
  }

  /// <summary>
  /// The flags of the parent's command line that a child gets in addition to its job's own arguments.
  /// </summary>
  internal static IEnumerable<string> FlagsToInherit(string jobArgs, string[] parentArgs)
  {
    return InheritedFlags.Where(flag => !ContainsArg(jobArgs, flag) &&
      parentArgs.Skip(1).Any(arg => string.Equals(arg, flag, StringComparison.OrdinalIgnoreCase)));
  }

  private static bool IsArg(string arg, string name)
  {
    return string.Equals(arg, name, StringComparison.OrdinalIgnoreCase) ||
           arg.StartsWith(name + "=", StringComparison.OrdinalIgnoreCase);
  }

  private void Kill()
  {
    if (process is null || process.HasExited)
      return;

    const int KillTimeOutMs = 2000; // ms

    try
    {
      process.Kill();
      if (!process.WaitForExit(KillTimeOutMs))
      {
        Test.Fail("Failed to kill process, it may be orphaned.");
      }
    }
    catch (Exception ex)
    {
      Test.Fail(ex);
    }
  }
}
