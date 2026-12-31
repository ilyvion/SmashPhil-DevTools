using System;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Xunit;

namespace DevTools.TestAdapter.Tests;

public sealed class TestExecutorTests
{
  private readonly ITestExecutor executor = new TestExecutor();

  [Fact]
  public void SelectedTestsWithoutARunContextFailTheRun()
  {
    TestCase[] tests = [new("Fixture.Test", new Uri(AdapterInfo.ExecutorUri), "/ide/bin/Tests.dll")];

    AssertMissingContextFailure(Record.Exception(() => executor.RunTests(tests, null, null)));
  }

  [Fact]
  public void WholeAssemblyWithoutARunContextFailsTheRun()
  {
    string[] sources = ["/ide/bin/Tests.dll"];

    AssertMissingContextFailure(Record.Exception(() => executor.RunTests(sources, null, null)));
  }

  private static void AssertMissingContextFailure(Exception exception)
  {
    Assert.IsType<InvalidOperationException>(exception);
    Assert.Contains("RunContext", exception.Message);
  }
}
