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

  private static readonly FieldInfo Logger = AccessTools.Field(typeof(DevLog), "logger");

  private static readonly FieldInfo[] RunState =
  [
    AccessTools.Field(typeof(Test), "<ActiveSession>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), "<Current>k__BackingField"),
    AccessTools.Field(typeof(TestRunner), nameof(TestRunner.OnTestRunnerStateChange)),
    Logger
  ];

  WorldGenerationSettings IWorldGeneration.WorldGenerationSettings { get; } = new();

  [Test]
  private IEnumerator FirstFixtureDoesNotRunInTheLoadedGame()
  {
    Game loadedGame = Verse.Current.Game;
    Expect.IsTrue(Verse.Current.ProgramState == ProgramState.Playing, "A game is loaded");
    RecordsGame.HasRun = false;

    yield return RunInner(firstFixture == TestType.Playing ? typeof(RecordsGameOnNewMap) : typeof(RecordsGame),
      firstFixture);

    Expect.IsTrue(RecordsGame.HasRun, "The fixture of the second run has run");
    Expect.IsFalse(ReferenceEquals(loadedGame, RecordsGame.Game), "It ran in the game that was loaded");
    ProgramState expectedState = firstFixture == TestType.Playing ? ProgramState.Playing : ProgramState.Entry;
    Expect.AreEqual(expectedState, RecordsGame.State);
    RecordsGame.Game = null;
  }

  [TestFixture(TestType.Playing)]
  [TestDescription("A run that can't leave the loaded game doesn't run any tests in it.")]
  internal class Test_MainMenuFails : IWorldGeneration
  {
    private const string Reason = "Going to the main menu fails on purpose";

    private static int attempts;

    WorldGenerationSettings IWorldGeneration.WorldGenerationSettings { get; } = new();

    [Test, ErrorsAllowed("^Exception thrown loading main menu", "^Exception thrown while running tests", Reason)]
    private IEnumerator NoFixtureRunsInTheLoadedGame()
    {
      Game loadedGame = Verse.Current.Game;
      Expect.IsTrue(Verse.Current.ProgramState == ProgramState.Playing, "A game is loaded");
      RecordsGame.HasRun = false;
      attempts = 0;

      using (new ScopedMethodHook(AccessTools.Method(typeof(GenScene), nameof(GenScene.GoToMainMenu)),
        prefix: new HarmonyMethod(typeof(Test_MainMenuFails), nameof(Throw))))
      {
        yield return RunInner(typeof(RecordsGame), TestType.MainMenu);
      }

      Expect.IsTrue(attempts > 0, "The second run has tried to go to the main menu");
      Expect.IsTrue(ReferenceEquals(loadedGame, Verse.Current.Game), "The game is still loaded");
      Expect.IsFalse(RecordsGame.HasRun, "The fixture of the second run has run");
      RecordsGame.Game = null;
    }

    private static void Throw()
    {
      attempts++;
      throw new InvalidOperationException(Reason);
    }
  }

  [TestFixture(TestType.Playing)]
  [TestDescription("A fixture that can't get to the main menu fails without running its tests in the loaded game.")]
  internal class Test_MainMenuFailsDuringRun(
    [Parameters(TestType.MainMenu, TestType.PostGameExit)] TestType fixtureType) : IWorldGeneration
  {
    private const string Reason = "Going to the main menu fails once on purpose";

    private static int attempts;

    WorldGenerationSettings IWorldGeneration.WorldGenerationSettings { get; } = new();

    [Test, ErrorsAllowed("^Exception thrown loading main menu", Reason)]
    private IEnumerator OnlyTheNextFixtureRuns()
    {
      Expect.IsTrue(Verse.Current.ProgramState == ProgramState.Playing, "A game is loaded");
      RecordsGame.HasRun = false;
      NeverReachesMainMenu.HasRun = false;
      attempts = 0;

      using (new ScopedMethodHook(AccessTools.Method(typeof(GenScene), nameof(GenScene.GoToMainMenu)),
        prefix: new HarmonyMethod(typeof(Test_MainMenuFailsDuringRun), nameof(ThrowOnSecondAttempt))))
      {
        // A PostGameExit fixture generates a game by itself, a MainMenu fixture only with settings for it.
        Type failing = fixtureType == TestType.MainMenu
          ? typeof(NeverReachesMainMenuFromNewWorld)
          : typeof(NeverReachesMainMenu);
        yield return RunInner(fixtureType, failing, typeof(RecordsGame));
      }

      Expect.IsTrue(attempts > 1, "The second run has tried to go to the main menu from the game it generated");
      Expect.IsFalse(NeverReachesMainMenu.HasRun, "The fixture that didn't get to the main menu has run");
      Expect.IsTrue(RecordsGame.HasRun, "The next fixture has run");
      Expect.AreEqual(ProgramState.Entry, RecordsGame.State);
      RecordsGame.Game = null;
    }

    // The first attempt is the second run leaving the game of the first.
    private static void ThrowOnSecondAttempt()
    {
      if (++attempts == 2)
        throw new InvalidOperationException(Reason);
    }

    private class NeverReachesMainMenu
    {
      public static bool HasRun { get; set; }

      [Test]
      protected void Record()
      {
        HasRun = true;
      }
    }

    private class NeverReachesMainMenuFromNewWorld : NeverReachesMainMenu, IWorldGeneration
    {
      WorldGenerationSettings IWorldGeneration.WorldGenerationSettings { get; } = new();
    }
  }

  private static IEnumerator RunInner(Type type, TestType testType)
  {
    return RunInner(testType, type);
  }

  private static IEnumerator RunInner(TestType testType, params Type[] types)
  {
    ITestFixture[] fixtures = Array.ConvertAll(types, ITestFixture (type) =>
    {
      TestFixture fixture = new(Test.Current.TestCase.Module, type, testType) { Args = [] };
      fixture.AddFromType(type);
      return fixture;
    });
    // The log of the second run would otherwise replace that of the first.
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
      new TestRunner(manager).Run();
      Stopwatch waiting = Stopwatch.StartNew();
      // The second run closes its log last, which has to happen before the first run gets its own back.
      while (TestRunner.Active || Logger.GetValue(null) != null)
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
