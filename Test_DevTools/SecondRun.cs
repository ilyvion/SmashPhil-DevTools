using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using DevTools.Testing;
using HarmonyLib;
using Verse;

namespace DevTools.Tests;

/// <summary>
/// Runs fixtures in a run of their own with the state of the current run set aside, so that they can fail without
/// failing the test that starts them.
/// </summary>
/// <remarks>
/// It ends in the main menu, so the test that starts it has to run there.
/// </remarks>
internal class SecondRun
{
  private const int TimeoutSeconds = 120;

  private static readonly FieldInfo Logger = AccessTools.Field(typeof(DevLog), "logger");

  private static readonly FieldInfo[] RunState =
  [
    AccessTools.Field(typeof(Test), "<ActiveSession>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), "<Current>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), nameof(TestRunner.OnTestRunnerStateChange)),
    Logger
  ];

  /// <summary>
  /// What the run wrote to its Test.log.
  /// </summary>
  public string[] Log { get; private set; } = [];

  /// <param name="testType">Type of all the fixtures.</param>
  /// <param name="types">Classes of the fixtures, in the order they run in.</param>
  /// <param name="tcpPort">Port that the results are sent to, or 0 to send none.</param>
  public IEnumerator Run(TestType testType, Type[] types, int tcpPort = 0)
  {
    ITestFixture[] fixtures = Array.ConvertAll(types, ITestFixture (type) =>
    {
      TestFixture fixture = new(Test.Current.TestCase.Module, type, testType) { Args = [] };
      fixture.MetaData.Load(type);
      fixture.AddFromType(type);
      return fixture;
    });
    // The log would otherwise replace that of the current run.
    string logFolder = Path.Combine(Path.GetTempPath(), $"DevTools_{Guid.NewGuid():N}");
    Manager manager = new(fixtures, logFolder);

    object[] outerState = Array.ConvertAll(RunState, static field => field.GetValue(null));
    try
    {
      foreach (FieldInfo field in RunState)
      {
        field.SetValue(null, null);
      }
      Test.Discover(manager);
      TestRunner runner = new(manager);
      if (tcpPort != 0)
      {
        runner.AddTcpConnection(tcpPort, "session");
      }
      runner.Run();
      Stopwatch waiting = Stopwatch.StartNew();
      // The log is closed last, which has to happen before the current run gets its own back.
      while (TestRunner.Active || Logger.GetValue(null) != null)
      {
        if (waiting.Elapsed.TotalSeconds > TimeoutSeconds)
          throw new TimeoutException("The second run didn't finish.");
        yield return null;
      }
      Log = File.ReadAllLines(Path.Combine(logFolder, Testing.Logger.Config.LogFileName));
    }
    finally
    {
      for (int i = 0; i < RunState.Length; i++)
      {
        RunState[i].SetValue(null, outerState[i]);
      }
      if (Directory.Exists(logFolder))
      {
        Directory.Delete(logFolder, recursive: true);
      }
    }
  }

  private class Manager(ITestFixture[] fixtures, string logFolder) : ITestManager
  {
    public string ConfigName => null;

    public ITestConfig Config { get; } = new TestConfig { log = new Testing.Logger.Config { folder = logFolder } };

    public IEnumerable<ITestFixture> TestFixtures { get; } = fixtures;

    public void RunAll()
    {
    }

    public void OnTestRunnerStart()
    {
    }

    public void OnTestRunnerEnd()
    {
    }
  }
}
