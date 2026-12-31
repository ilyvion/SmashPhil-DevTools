using System;
using System.Collections;
using System.Linq;
using System.Text.RegularExpressions;
using DevTools.Testing;
using Verse;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
[TestDescription("A fixture that can't be created is reported with its tests skipped, and the run goes on with the next.")]
internal class Test_FailingFixtures
{
  private const string Reason = "Fixture is broken";

  private const string GeneratesGame = "Generating world";

  private const int CustomMapSize = 100;

  // The label of a result can have a duration after it, and a failure has its reason there.
  private static readonly Regex LoggedStep = new($@"^(?:--\t)?\[(\w+)\]\s+(\w+)|^({GeneratesGame})");

  [TestCase(typeof(ConstructorThrows))]
  [TestCase(typeof(SettingsThrow))]
  private IEnumerator NextFixtureRunsInMainMenu(Type failing)
  {
    SecondRun run = new();
    yield return run.Run(TestType.MainMenu, [failing, typeof(Passes)]);

    ExpectSteps(run, [.. FailedSteps(failing), .. PassedSteps(typeof(Passes))]);
  }

  [TestCase(typeof(ConstructorThrows))]
  [TestCase(typeof(SettingsThrow))]
  private IEnumerator NextFixtureGetsItsGameInPostGameExit(Type failing)
  {
    SecondRun run = new();
    yield return run.Run(TestType.PostGameExit, [failing, typeof(Passes)]);

    ExpectSteps(run, [.. FailedSteps(failing), GeneratesGame, .. PassedSteps(typeof(Passes))]);
  }

  [TestCase(typeof(ConstructorThrows))]
  [TestCase(typeof(SettingsThrow))]
  private IEnumerator DefaultMapComesBackAfterACustomMap(Type failing)
  {
    PassesOnCustomMap.MapSize = 0;
    Passes.MapSize = 0;

    SecondRun run = new();
    yield return run.Run(TestType.Playing, [typeof(PassesOnCustomMap), failing, typeof(Passes)]);

    ExpectSteps(run,
    [
      GeneratesGame, .. PassedSteps(typeof(PassesOnCustomMap)),
      .. FailedSteps(failing),
      GeneratesGame, .. PassedSteps(typeof(Passes))
    ]);
    Expect.AreEqual(CustomMapSize, PassesOnCustomMap.MapSize);
    Expect.AreEqual(MapGenerationSettings.Default.size, Passes.MapSize);
  }

  private static string[] FailedSteps(Type fixture)
  {
    return [$"Failed {fixture.Name}", $"Skipped {nameof(Passes.Record)}"];
  }

  private static string[] PassedSteps(Type fixture)
  {
    return [$"Passed {fixture.Name}", $"Passed {nameof(Passes.Record)}"];
  }

  private static void ExpectSteps(SecondRun run, string[] expected)
  {
    string[] steps = run.Log.Select(static line => LoggedStep.Match(line)).Where(static match => match.Success)
      .Select(static match => match.Groups[3].Success
        ? match.Groups[3].Value
        : $"{match.Groups[1].Value} {match.Groups[2].Value}").ToArray();
    Expect.AreEqual(string.Join(", ", expected), string.Join(", ", steps));
    Expect.IsTrue(run.Log.Any(static line => line.StartsWith("[Failed]") && line.Contains(Reason)),
      "The failed fixture's line has the reason");
  }

  internal class Passes
  {
    public static int MapSize { get; set; }

    [Test]
    public virtual void Record()
    {
      MapSize = Find.CurrentMap?.Size.x ?? 0;
    }
  }

  internal class PassesOnCustomMap : Passes, IMapGeneration
  {
    public new static int MapSize { get; set; }

    MapGenerationSettings IMapGeneration.MapGenerationSettings { get; } = new() { size = CustomMapSize };

    [Test]
    public override void Record()
    {
      MapSize = Find.CurrentMap.Size.x;
    }
  }

  internal class ConstructorThrows : Passes
  {
    public ConstructorThrows()
    {
      throw new InvalidOperationException(Reason);
    }
  }

  internal class SettingsThrow : Passes, IMapGeneration
  {
    MapGenerationSettings IMapGeneration.MapGenerationSettings => throw new InvalidOperationException(Reason);
  }
}
