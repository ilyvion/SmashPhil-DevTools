using System;
using DevTools.Testing;
using UnityEngine.Assertions;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
[TestDescription("The runner stops a test or fixture when its set-up reports a failure, so every kind of failure has to be reported.")]
internal class Test_SetUpResult
{
  [TestCase(typeof(Throws))]
  [TestCase(typeof(FailsExpect))]
  [TestCase(typeof(FailsBeforePassing))]
  private void FailureIsReported(Type type)
  {
    Assert.IsFalse(Run(type, static (fixture, instance) => fixture.OneTimeSetUp(instance)), nameof(ITestFixture.OneTimeSetUp));
    Assert.IsFalse(Run(type, static (fixture, instance) => fixture.SetUp(instance)), nameof(ITestFixture.SetUp));
    Assert.IsFalse(Run(type, static (fixture, instance) => fixture.TearDown(instance)), nameof(ITestFixture.TearDown));
    Assert.IsFalse(Run(type, static (fixture, instance) => fixture.OneTimeTearDown(instance)), nameof(ITestFixture.OneTimeTearDown));
  }

  [TestCase(typeof(Passes))]
  [TestCase(typeof(HasNoMethods))]
  private void SuccessIsReported(Type type)
  {
    Assert.IsTrue(Run(type, static (fixture, instance) => fixture.OneTimeSetUp(instance)), nameof(ITestFixture.OneTimeSetUp));
    Assert.IsTrue(Run(type, static (fixture, instance) => fixture.SetUp(instance)), nameof(ITestFixture.SetUp));
    Assert.IsTrue(Run(type, static (fixture, instance) => fixture.TearDown(instance)), nameof(ITestFixture.TearDown));
    Assert.IsTrue(Run(type, static (fixture, instance) => fixture.OneTimeTearDown(instance)), nameof(ITestFixture.OneTimeTearDown));
  }

  [Test]
  private void TearDownResultIgnoresTheFailureOfTheTest()
  {
    Assert.IsTrue(Run(typeof(Passes), TearDownAfterFailure));
    Assert.IsFalse(Run(typeof(Throws), TearDownAfterFailure));
    return;

    static bool TearDownAfterFailure(ITestFixture fixture, object instance)
    {
      Test.Fail("The test itself failed");
      return fixture.TearDown(instance);
    }
  }

  /// <summary>
  /// Runs a part of a fixture's lifecycle without letting its failures fail the current test.
  /// </summary>
  private static bool Run(Type type, Func<ITestFixture, object, bool> part)
  {
    TestFixture fixture = new(Test.Current.TestCase.Module, type, TestType.MainMenu) { Args = [] };
    fixture.AddFromType(type);
    Test.ResultSnapshot resultsBefore = new(Test.Current);
    try
    {
      return part(fixture, fixture.CreateInstance());
    }
    finally
    {
      resultsBefore.Restore();
    }
  }

  private class Throws
  {
    [OneTimeSetUp, SetUp, TearDown, OneTimeTearDown]
    private void Method()
    {
      throw new InvalidOperationException("Set-up or tear-down failed");
    }
  }

  private class FailsExpect
  {
    [OneTimeSetUp, SetUp, TearDown, OneTimeTearDown]
    private void Method()
    {
      Expect.IsTrue(false, "Set-up or tear-down failed");
    }
  }

  private class FailsBeforePassing
  {
    [OneTimeSetUp, SetUp, TearDown, OneTimeTearDown, ExecutionPriority(Priority.First)]
    private void Fails()
    {
      Expect.IsTrue(false, "Set-up or tear-down failed");
    }

    [OneTimeSetUp, SetUp, TearDown, OneTimeTearDown, ExecutionPriority(Priority.Last)]
    private void Passes()
    {
      Expect.IsTrue(true);
    }
  }

  private class Passes
  {
    [OneTimeSetUp, SetUp, TearDown, OneTimeTearDown]
    private void Method()
    {
      Expect.IsTrue(true);
    }
  }

  private class HasNoMethods;
}
