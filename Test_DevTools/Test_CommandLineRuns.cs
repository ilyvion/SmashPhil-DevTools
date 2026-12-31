using System;
using System.IO;
using System.Linq;
using DevTools.Testing;
using Logger = DevTools.Testing.Logger;

namespace DevTools.Tests;

/// <summary>
/// Reading several runs from one command line, and what they share: the exit code and the log.
/// </summary>
[TestFixture(TestType.MainMenu)]
internal class Test_CommandLineRuns
{
  [Test]
  private void WithoutKindOfTestRunsUnitTests()
  {
    CommandRunner.Result result = CommandRunner.Parse(["game", "--pid", "some.mod", "--where", "A"]);
    Expect.AreEqual("some.mod", result.packageId);
    Expect.AreEqual("Unit::A:", Describe(result));
  }

  [Test]
  private void EveryKindOfTestStartsARun()
  {
    CommandRunner.Result result = CommandRunner.Parse(
      ["game", "--test", "--test-plan", "One", "-p", "Two", "--smoke-test", "-t", "--exit"]);
    Expect.AreEqual("Unit::: Plan:One:: Plan:Two:: Smoke::: Unit:::", Describe(result));
    Expect.IsTrue(result.exitOnFinish);
  }

  [Test]
  private void FiltersBelongToTheRunBeforeThem()
  {
    CommandRunner.Result result = CommandRunner.Parse(
      ["game", "--test", "--where", "A", "--test-file", "list", "--test-plan", "One", "--test-plan", "Two", "-w", "B"]);
    Expect.AreEqual("Unit::A:list Plan:One:: Plan:Two:B:", Describe(result));
  }

  [Test]
  private void FilterBeforeTheFirstRunBelongsToIt()
  {
    CommandRunner.Result result = CommandRunner.Parse(["game", "--where", "A", "--test", "--test-plan", "One"]);
    Expect.AreEqual("Unit::A: Plan:One::", Describe(result));
  }

  [Test]
  private void PlanWithoutNameHasNone()
  {
    CommandRunner.Result result = CommandRunner.Parse(["game", "--test", "--test-plan"]);
    Expect.AreEqual("Unit::: Plan:::", Describe(result));
    Expect.IsNull(result.Runs[1].TestPlan);
  }

  [Test]
  private void PlanGivenTwiceIsFound()
  {
    Expect.AreEqual("Test plan One is given more than once.",
      RepeatedPlan("--test-plan", "One", "--test-plan", "Two", "-p", "One"));
    Expect.AreEqual("Test plan one is given more than once.",
      RepeatedPlan("--test-plan", "One", "--test-plan", "one", "--where", "A"));
  }

  [Test]
  private void PlansWithTheSameChildLogsAreFound()
  {
    Expect.AreEqual(
      "Test plans My plan and My_plan can't run in the same launch, since their child logs have the same name.",
      RepeatedPlan("--test-plan", "My plan", "--test-plan", "Two", "--test-plan", "My_plan"));
    Expect.AreEqual(
      "Test plans My plan and my/plan can't run in the same launch, since their child logs have the same name.",
      RepeatedPlan("--test-plan", "My plan", "--test-plan", "my/plan"));
  }

  [Test]
  private void OtherRunsCanBeRepeated()
  {
    Expect.IsNull(RepeatedPlan("--test-plan", "One", "--test-plan", "Two"));
    Expect.IsNull(RepeatedPlan("--test", "--test", "--smoke-test", "--smoke-test", "--test-plan", "One"));
  }

  [Test]
  private void ExitCodeCoversEveryRun()
  {
    Expect.AreEqual(0, ExitCode(RunResult.Passed, RunResult.Passed));
    Expect.AreEqual(1, ExitCode(RunResult.Failed, RunResult.Passed));
    Expect.AreEqual(1, ExitCode(RunResult.Passed, RunResult.Failed));
    Expect.AreEqual(2, ExitCode(RunResult.Incomplete, RunResult.Passed));
    Expect.AreEqual(1, ExitCode(RunResult.Failed, RunResult.Incomplete));
    Expect.AreEqual(1, ExitCode(RunResult.Incomplete, RunResult.Failed));
  }

  [Test]
  private void FailFastAppliesToTheWholeCommandLine()
  {
    Expect.IsFalse(CommandRunner.Parse(["game", "--test", "--exit"]).failFast);
    foreach (string[] args in new string[][]
    {
      ["game", "--fail-fast", "--test", "--where", "A", "--test-plan", "One"],
      ["game", "--test", "--fail-fast", "--where", "A", "--test-plan", "One"],
      ["game", "--test", "--where", "A", "--test-plan", "One", "--fail-fast"]
    })
    {
      CommandRunner.Result result = CommandRunner.Parse(args);
      Expect.IsTrue(result.failFast);
      Expect.AreEqual("Unit::A: Plan:One::", Describe(result));
    }
  }

  [Test]
  private void FailFastLeavesOutTheRunsAfterAFailure()
  {
    Expect.AreEqual(2, StartedRuns(failFast: true, RunResult.Passed, RunResult.Failed, RunResult.Passed));
    Expect.AreEqual(3, StartedRuns(failFast: false, RunResult.Passed, RunResult.Failed, RunResult.Passed));
  }

  [Test]
  private void FailFastGoesOnAfterARunWithoutTests()
  {
    Expect.AreEqual(3, StartedRuns(failFast: true, RunResult.Incomplete, RunResult.Passed, RunResult.Passed));
    Expect.AreEqual(2, StartedRuns(failFast: true, RunResult.Incomplete, RunResult.Failed, RunResult.Passed));
  }

  [Test]
  private void FailFastEndsARunAtItsFirstFailedTest()
  {
    Expect.IsTrue(StopsAt(Status.Failed, failFast: true));
    Expect.IsFalse(StopsAt(Status.Passed, failFast: true));
    Expect.IsFalse(StopsAt(Status.Skipped, failFast: true));
    Expect.IsFalse(StopsAt(Status.Failed, failFast: false));
  }

  [Test]
  private void ChildOfATestPlanInheritsFailFast()
  {
    Expect.AreEqual("--fail-fast", InheritedFlags("--test --exit", "game", "--test-plan", "One", "--fail-fast"));
    Expect.AreEqual("", InheritedFlags("--test --exit --fail-fast", "game", "--test-plan", "One", "--fail-fast"));
    Expect.AreEqual("", InheritedFlags("--test --exit", "game", "--test-plan", "One"));
  }

  [Test]
  private void ChildLogsOfSeveralPlansHaveDifferentNames()
  {
    Expect.AreEqual("-child0", TestProcess.GetLogSuffix("One", 0, includePlan: false));
    Expect.AreEqual("-One-child0", TestProcess.GetLogSuffix("One", 0, includePlan: true));
    Expect.AreEqual("-My_plan_2-child1", TestProcess.GetLogSuffix("My plan/2", 1, includePlan: true));
  }

  [Test]
  private void AppendedLogKeepsWhatTheFileContains()
  {
    string folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString());
    try
    {
      Logger.Config config = new() { folder = folder };
      Write(config, "stale", append: false);
      Write(config, "first", append: false);
      Write(config, "second", append: true);

      string[] lines = File.ReadAllLines(config.FullPath);
      Expect.IsFalse(lines.Contains("stale"));
      Expect.IsTrue(lines.Contains("first"));
      Expect.IsTrue(lines.Contains("second"));
      Expect.IsTrue(Array.IndexOf(lines, "first") < Array.IndexOf(lines, "second"));
    }
    finally
    {
      if (Directory.Exists(folder))
        Directory.Delete(folder, recursive: true);
    }
  }

  private static void Write(Logger.Config config, string message, bool append)
  {
    using Logger logger = Logger.Create<TextLogWriter>(config, append);
    logger.Write(message);
  }

  private static string RepeatedPlan(params string[] args)
  {
    return CommandRunner.FindRepeatedPlan(CommandRunner.Parse(["game", .. args]).Runs);
  }

  private static int ExitCode(params RunResult[] results)
  {
    return TestRunSequence.ExitCode(results.Aggregate(RunResult.Passed, TestRunSequence.Combine));
  }

  private static int StartedRuns(bool failFast, params RunResult[] results)
  {
    TestRunSequence.RunProgress progress = new(results.Length, failFast);
    int started = 0;
    while (progress.MoveNext())
    {
      started++;
      progress.Finish(results[progress.Index]);
    }
    return started;
  }

  private static bool StopsAt(Status status, bool failFast)
  {
    TestRunner runner = new(testManager: null);
    new TestRunSequence(exitAtEnd: true, failFast).Add(runner, "unit tests", "Test runner");
    ITestCase testCase = new TestFixture(Test.Current.TestCase.Module, typeof(Test_CommandLineRuns), TestType.MainMenu);
    testCase.Status = status;
    return runner.ShouldStop(testCase);
  }

  private static string InheritedFlags(string jobArgs, params string[] parentArgs)
  {
    return string.Join(" ", TestProcess.FlagsToInherit(jobArgs, parentArgs));
  }

  // Each run as "type:plan:filter:test file".
  private static string Describe(CommandRunner.Result result)
  {
    return string.Join(" ", result.Runs.Select(run =>
      $"{run.Type}:{run.TestPlan}:{run.Expression}:{run.TestListFile}"));
  }
}
