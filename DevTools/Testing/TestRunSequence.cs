using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using UnityEngine;
using Verse;

namespace DevTools.Testing;

/// <summary>
/// Executes one or more test runs, one after the other in the same instance of the game, and either quits the game
/// or shows the results once all of them have finished.
/// </summary>
internal sealed class TestRunSequence
{
  // Unlike the end line of any single run, so that it marks the end of the whole sequence.
  private const string EndLabel = "All test runs";

  private readonly List<Entry> runs = [];
  private readonly bool exitAtEnd;
  private readonly bool failFast;

  private int tcpPort;
  private string tcpSessionId;

  /// <param name="exitAtEnd">Whether to quit the game after the last run.</param>
  /// <param name="failFast">Whether the first failure ends the run it is in and leaves out the runs after it.</param>
  public TestRunSequence(bool exitAtEnd, bool failFast = false)
  {
    this.exitAtEnd = exitAtEnd;
    this.failFast = failFast;
  }

  /// <param name="runner">Runner with the tests to execute.</param>
  /// <param name="description">What the run executes, for the line that starts it in the log.</param>
  /// <param name="endLabel">Start of the line that has the run's result.</param>
  public void Add(TestRunner runner, string description, string endLabel)
  {
    if (failFast)
    {
      runner.AddStopCondition(static testCase => testCase.Status == Status.Failed);
    }
    runs.Add(new Entry(runner, description, endLabel));
  }

  public void AddTcpConnection(int port, string sessionId)
  {
    tcpPort = port;
    tcpSessionId = sessionId;
  }

  public void Start()
  {
    LongEventHandler.ExecuteWhenFinished(delegate
    {
      // Only 1 test routine can be active at a time. Tests must run on the main thread due to
      // Unity's lack of thread safety. If multiple tests are ran at the same time, it would need
      // to be in a separate process.
      if (TestRunner.Active)
      {
        Log.Error("Trying to start test runner when one is already in progress.");
        return;
      }
      CoroutineObject.Instance.StartCoroutine(Execute());
    });
  }

  /// <summary>
  /// The result of a sequence that has had <paramref name="total"/> as its result so far.
  /// </summary>
  internal static RunResult Combine(RunResult total, RunResult next)
  {
    return next > total ? next : total;
  }

  internal static int ExitCode(RunResult result)
  {
    return result switch
    {
      RunResult.Passed => 0,
      RunResult.Failed => 1,
      RunResult.Incomplete => CommandRunner.NothingToRunExitCode,
      _ => throw new NotImplementedException(result.ToString())
    };
  }

  private IEnumerator Execute()
  {
    using TcpBridge tcp = tcpPort != 0 ? new TcpBridge(tcpPort, tcpSessionId, Stopwatch.StartNew()) : null;
    // The log of a test plan's child process is also its parent's, which has lines like these of its own.
    bool isAnnounced = runs.Count > 1 && !TestProcess.IsChild;
    HashSet<string> startedLogs = [];
    RunProgress progress = new(runs.Count, failFast);
    while (progress.MoveNext())
    {
      Entry run = runs[progress.Index];
      TestRunner runner = run.runner;
      Logger.Config logConfig = runner.testManager.Config.LogConfig;

      // The managers can have different log settings, so each run opens the log anew, but only the first run that uses
      // a file may clear it.
      using DevLog.Enabler logEnabler = new(logConfig, append: !startedLogs.Add(logConfig.FullPath));
      if (isAnnounced)
      {
        DevLog.Write($"Test run {progress.Index + 1} of {runs.Count}: {run.description}");
        DevLog.WriteLine();
      }
      runner.Tcp = tcp;

      Exception exception = null;
      yield return GuardedRoutine.Run(runner.Routine(requireTests: exitAtEnd), ex => exception ??= ex);
      RunResult result = runner.Result;
      if (exception != null)
      {
        result = RunResult.Failed;
        string message = $"Exception thrown while running tests, the run was aborted.\n{SafeFormat.Exception(exception)}";
        Log.Error(message);
        DevLog.Write(message);
        // The next run expects to start there.
        yield return GuardedRoutine.Run(runner.LoadMainMenu(),
          ex => Log.Error($"Exception thrown loading main menu.\n{SafeFormat.Exception(ex)}"));
      }
      progress.Finish(result);

      if (exitAtEnd && result != RunResult.Incomplete)
      {
        DevLog.Write($"{run.endLabel} finished. Result: {result}");
      }
      if (!isAnnounced || progress.HasNext)
        continue;

      if (progress.Index < runs.Count - 1)
      {
        DevLog.Write($"Left out after a failure: {string.Join(", ",
          runs.Skip(progress.Index + 1).Select(leftOut => leftOut.description))}");
      }
      if (exitAtEnd)
      {
        DevLog.Write($"{EndLabel} finished. Result: {progress.Total}");
      }
    }

    if (exitAtEnd)
    {
      Application.Quit(ExitCode(progress.Total));
    }
    else
    {
      (runs[progress.Index].runner.testManager as IDevToolWithMenu)?.OpenMenu();
    }
  }

  /// <summary>
  /// Which of several runs is the current one, and the result of those that have finished.
  /// </summary>
  internal sealed class RunProgress(int count, bool failFast)
  {
    public int Index { get; private set; } = -1;

    public RunResult Total { get; private set; } = RunResult.Passed;

    public bool HasNext => Index < count - 1 && !(failFast && Total == RunResult.Failed);

    public bool MoveNext()
    {
      if (!HasNext)
        return false;
      Index++;
      return true;
    }

    public void Finish(RunResult result)
    {
      Total = Combine(Total, result);
    }
  }

  private sealed class Entry(TestRunner runner, string description, string endLabel)
  {
    public readonly TestRunner runner = runner;
    public readonly string description = description;
    public readonly string endLabel = endLabel;
  }
}

/// <summary>
/// Result of a test run, or of several, from best to worst.
/// </summary>
internal enum RunResult
{
  Passed,

  /// <summary>
  /// No test matched the selection.
  /// </summary>
  Incomplete,

  Failed
}
