using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;
using Xunit;

namespace DevTools.TestAdapter.Tests;

public sealed class TestSessionTests : IDisposable
{
  private static readonly TimeSpan timeout = TimeSpan.FromSeconds(20);

  private readonly RunContext context = new();
  private readonly RecordingHandle handle = new();
  private readonly TestSession session;

  public TestSessionTests()
  {
    session = new TestSession(new RunSettings(context.RunSettings), context);
  }

  public void Dispose()
  {
    session.Dispose();
  }

  [Fact]
  public async Task CompleteSessionRecordsItsResults()
  {
    await Run(StandInGame.Behavior.Complete);

    AssertResultRecorded();
  }

  // VS Code drops results from an assembly that it didn't start, such as the game's copy.
  [Fact]
  public async Task ResultOfAnUnselectedTestBelongsToTheSelectedTestsAssembly()
  {
    session.LoadTests([new TestCase("Fixture.Other", new Uri(AdapterInfo.ExecutorUri), "/ide/bin/Tests.dll")]);

    await Run(StandInGame.Behavior.Complete);

    AssertResultRecorded();
    Assert.Equal("/ide/bin/Tests.dll", handle.Results[0].TestCase.Source);
  }

  [Fact]
  public async Task ResultInARunOfAWholeAssemblyBelongsToThatAssembly()
  {
    session.AddSource("/ide/bin/Tests.dll");

    await Run(StandInGame.Behavior.Complete);

    AssertResultRecorded();
    Assert.Equal("/ide/bin/Tests.dll", handle.Results[0].TestCase.Source);
  }

  // An IDE takes the last part of the name for the test and the rest for its class.
  [Theory]
  [InlineData(true)]
  [InlineData(false)]
  public async Task ResultOfAFixtureIsNamedLikeATestInIt(bool selected)
  {
    if (selected)
    {
      session.LoadTests([
        new TestCase("Fixture.Test.NeverRuns", new Uri(AdapterInfo.ExecutorUri), "/ide/bin/Tests.dll")
      ]);
    }

    await Run(StandInGame.Behavior.CompleteWithFailedFixture);

    Assert.Equal(["Fixture.Test.NeverRuns", "Fixture.Test.Test"],
      handle.Results.ConvertAll(result => result.TestCase.FullyQualifiedName));
  }

  [Fact]
  public async Task ExitBeforeConnectingFailsTheRun()
  {
    Exception exception = await Record.ExceptionAsync(() => Run(StandInGame.Behavior.CrashBeforeConnecting));

    AssertGameFailure(exception, $"code {StandInGame.CrashExitCode}");
    Assert.Empty(handle.Results);
  }

  [Fact]
  public async Task ExitDuringTheTestsFailsTheRunAndKeepsItsResults()
  {
    Exception exception = await Record.ExceptionAsync(() => Run(StandInGame.Behavior.CrashDuringTests));

    AssertGameFailure(exception, $"code {StandInGame.CrashExitCode}");
    AssertResultRecorded();
  }

  [Fact]
  public async Task LostConnectionFailsTheRunWhileTheGameStaysOpen()
  {
    Exception exception = await Record.ExceptionAsync(() => Run(StandInGame.Behavior.DisconnectAndStayOpen));

    AssertGameFailure(exception, "connection");
    AssertResultRecorded();
  }

  [Fact]
  public async Task StopEndsTheWaitForTheConnection()
  {
    Task run = Run(StandInGame.Behavior.NeverConnect);
    session.Stop();

    await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);
  }

  private async Task Run(StandInGame.Behavior behavior)
  {
    session.AddArg($"{StandInGame.BehaviorArg} {behavior}");
    Task run = session.RunAsync(handle);
    Assert.True(await Task.WhenAny(run, Task.Delay(timeout)) == run, "The run doesn't end.");
    await run;
  }

  private static void AssertGameFailure(Exception exception, string reason)
  {
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Contains(reason, exception.Message);
  }

  private void AssertResultRecorded()
  {
    TestResult result = Assert.Single(handle.Results);
    Assert.Equal("Fixture.Test", result.TestCase.FullyQualifiedName);
    Assert.Equal(TestOutcome.Passed, result.Outcome);
  }

  private sealed class RunContext : IRunContext, IRunSettings
  {
    public IRunSettings RunSettings => this;

    public string SettingsXml => $"""
      <RunSettings>
        <TestRunParameters>
          <Parameter name="DevTools.PackageId" value="author.mod" />
          <Parameter name="DevTools.RimWorldExePath" value="{StandInGame.ExePath}" />
        </TestRunParameters>
      </RunSettings>
      """;

    public bool KeepAlive => false;

    public bool InIsolation => false;

    public bool IsDataCollectionEnabled => false;

    public bool IsBeingDebugged => false;

    public string TestRunDirectory => null;

    public string SolutionDirectory => null;

    public ITestCaseFilterExpression GetTestCaseFilter(IEnumerable<string> supportedProperties,
      Func<string, TestProperty> propertyProvider)
    {
      return null;
    }

    public ISettingsProvider GetSettings(string settingsName)
    {
      return null;
    }
  }

  private sealed class RecordingHandle : IFrameworkHandle
  {
    public List<TestResult> Results { get; } = [];

    public bool EnableShutdownAfterTestRun { get; set; }

    public void RecordResult(TestResult testResult)
    {
      Results.Add(testResult);
    }

    public void RecordStart(TestCase testCase)
    {
    }

    public void RecordEnd(TestCase testCase, TestOutcome outcome)
    {
    }

    public void RecordAttachments(IList<AttachmentSet> attachmentSets)
    {
    }

    public void SendMessage(TestMessageLevel testMessageLevel, string message)
    {
    }

    public int LaunchProcessWithDebuggerAttached(string filePath, string workingDirectory, string arguments,
      IDictionary<string, string> environmentVariables)
    {
      throw new NotSupportedException();
    }
  }
}
