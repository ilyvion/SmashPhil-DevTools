using System;
using DevTools.Testing;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
[TestDescription("An exception while a fixture is created is handed to the runner, since one that escapes aborts the run.")]
internal class Test_CreateInstance
{
  [TestCase(typeof(ConstructorThrows))]
  [TestCase(typeof(SettingsThrow))]
  private void ExceptionIsReturned(Type type)
  {
    bool created = TestRunner.TryCreateInstance(Fixture(type), out object instance, out _, out Exception exception);
    Expect.IsFalse(created);
    Expect.IsNull(instance);
    Expect.AreEqual("Fixture is broken", exception?.GetBaseException().Message);
  }

  [Test]
  private void WorkingFixtureIsCreated()
  {
    bool created =
      TestRunner.TryCreateInstance(Fixture(typeof(Works)), out object instance, out _, out Exception exception);
    Expect.IsTrue(created);
    Expect.IsTrue(instance is Works);
    Expect.IsNull(exception);
  }

  private static TestFixture Fixture(Type type)
  {
    return new TestFixture(Test.Current.TestCase.Module, type, TestType.MainMenu) { Args = [] };
  }

  private class ConstructorThrows
  {
    public ConstructorThrows()
    {
      throw new InvalidOperationException("Fixture is broken");
    }
  }

  private class SettingsThrow : IMapGeneration
  {
    MapGenerationSettings IMapGeneration.MapGenerationSettings =>
      throw new InvalidOperationException("Fixture is broken");
  }

  private class Works;
}
