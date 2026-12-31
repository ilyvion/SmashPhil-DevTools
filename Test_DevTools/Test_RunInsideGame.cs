using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using DevTools.Testing;
using HarmonyLib;
using Verse;

namespace DevTools.Tests;

/// <summary>
/// Starts a second run from the game that this fixture runs in, with the state of the first run set aside.
/// </summary>
/// <remarks>
/// The second run ends in the main menu. The world settings make the first run generate a new game afterwards.
/// </remarks>
[TestFixture(TestType.Playing)]
[TestDescription("A run that is started inside a game leaves that game before its first fixture.")]
internal class Test_RunInsideGame([Parameters(TestType.MainMenu, TestType.Playing)] TestType firstFixture)
  : IWorldGeneration
{
  private const int TimeoutSeconds = 120;

  private static readonly FieldInfo[] RunState =
  [
    AccessTools.Field(typeof(Test), "<ActiveSession>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), "<Current>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), nameof(TestRunner.OnTestRunnerStateChange)),
    AccessTools.Field(typeof(DevLog), "logger")
  ];

  WorldGenerationSettings IWorldGeneration.WorldGenerationSettings { get; } = new();

  [Test]
  private IEnumerator FirstFixtureDoesNotRunInTheLoadedGame()
  {
    Game loadedGame = Verse.Current.Game;
    Expect.IsTrue(Verse.Current.ProgramState == ProgramState.Playing, "A game is loaded");
    RecordsGame.HasRun = false;

    yield return RunInner(firstFixture == TestType.Playing ? typeof(RecordsGameOnNewMap) : typeof(RecordsGame));

    Expect.IsTrue(RecordsGame.HasRun, "The fixture of the second run has run");
    Expect.IsFalse(ReferenceEquals(loadedGame, RecordsGame.Game), "It ran in the game that was loaded");
    ProgramState expectedState = firstFixture == TestType.Playing ? ProgramState.Playing : ProgramState.Entry;
    Expect.AreEqual(expectedState, RecordsGame.State);
    RecordsGame.Game = null;
  }

  private IEnumerator RunInner(Type type)
  {
    TestFixture fixture = new(Test.Current.TestCase.Module, type, firstFixture) { Args = [] };
    fixture.AddFromType(type);
    // The log of the second run would otherwise replace that of the first.
    string logFolder = Path.Combine(Path.GetTempPath(), $"DevTools_{Guid.NewGuid():N}");
    Manager manager = new(fixture, logFolder);

    object[] outerState = Array.ConvertAll(RunState, static field => field.GetValue(null));
    try
    {
      foreach (FieldInfo field in RunState)
      {
        field.SetValue(null, null);
      }
      Test.Discover(manager);
      new TestRunner(manager).Run();
      Stopwatch waiting = Stopwatch.StartNew();
      while (TestRunner.Active)
      {
        if (waiting.Elapsed.TotalSeconds > TimeoutSeconds)
          throw new TimeoutException("The second run didn't finish.");
        yield return null;
      }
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

  private class RecordsGame
  {
    public static bool HasRun { get; set; }

    public static Game Game { get; set; }

    public static ProgramState State { get; private set; }

    [Test]
    protected void Record()
    {
      HasRun = true;
      Game = Verse.Current.Game;
      State = Verse.Current.ProgramState;
    }
  }

  // With only map settings, a fixture gets a new map in the game that is loaded, if there is one.
  private class RecordsGameOnNewMap : RecordsGame, IMapGeneration
  {
    MapGenerationSettings IMapGeneration.MapGenerationSettings => MapGenerationSettings.Default;
  }

  private class Manager(ITestFixture fixture, string logFolder) : ITestManager
  {
    public string ConfigName => null;

    public ITestConfig Config { get; } = new TestConfig { log = new Testing.Logger.Config { folder = logFolder } };

    public IEnumerable<ITestFixture> TestFixtures { get; } = [fixture];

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
