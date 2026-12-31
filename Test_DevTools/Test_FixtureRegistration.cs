using System;
using System.Linq;
using System.Text.RegularExpressions;
using DevTools.Testing;
using UnityEngine.Assertions;
using Verse;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
internal class Test_FixtureRegistration
{
  private const string NullArgumentsLogged = "^Unable to register .*argument array.* is null";

  [Test]
  private void ArgumentsWithTheSameTextEachGetAFixture()
  {
    ITestFixture[] fixtures = Register(typeof(SameTextFixture));
    Assert.AreEqual(SameTextFixture.Values.Length, fixtures.Length);
    for (int i = 0; i < fixtures.Length; i++)
    {
      string suffix = i == 0 ? "" : $"#{i + 1}";
      string fullName = $"{typeof(SameTextFixture).FullName}({SameTextFixture.Values[i]}){suffix}";
      Assert.AreEqual(fullName, fixtures[i].FullName);
      Assert.AreEqual(1, fixtures[i].Args.Length);
      Assert.IsTrue(ReferenceEquals(SameTextFixture.Values[i], fixtures[i].Args[0]));
      Assert.AreEqual(2, fixtures[i].TestFunctions.Count());
      Assert.IsTrue(fixtures[i].TestFunctions.All(function => function.FullName == $"{fullName}.{function.Name}"));
    }
  }

  [Test]
  private void NestedFixturesWithTheSameNameAreAllRegistered()
  {
    ITestFixture[] fixtures = Register(typeof(OuterA.SameName), typeof(OuterB.SameName));
    Assert.AreEqual(2, fixtures.Length);
    Assert.AreEqual(typeof(OuterA.SameName), fixtures[0].Type);
    Assert.AreEqual(typeof(OuterB.SameName), fixtures[1].Type);
  }

  [Test, ErrorsAllowed(NullArgumentsLogged)]
  private void TestWithNullForItsParametersIsLeftOutAlone()
  {
    TestFixture fixture = new(new AssemblyModule(GetType().Assembly), typeof(NullForAMethod), TestType.MainMenu);
    fixture.AddFromType(typeof(NullForAMethod));

    string[] names = fixture.TestFunctions.Select(function => function.Name).OrderBy(name => name).ToArray();
    Assert.AreEqual($"{nameof(NullForAMethod.After)},{nameof(NullForAMethod.Before)}", string.Join(",", names));
    NullForAMethod instance = new();
    Assert.IsTrue(((ITestFixture)fixture).SetUp(instance));
    Assert.IsTrue(instance.isSetUp);
    AssertLogged($"{nameof(NullForAMethod)}.{nameof(NullForAMethod.NullArguments)}");
  }

  [Test, ErrorsAllowed(NullArgumentsLogged)]
  private void FixtureWithNullForItsParametersIsNotCreated()
  {
    Type type = typeof(NullForTheConstructor);
    TestFixture[] fixtures = TestExtensions.CreateAllFixtures(
      () => new TestFixture(new AssemblyModule(type.Assembly), type, TestType.MainMenu), type,
      type.GetConstructors()[0]).ToArray();

    Assert.AreEqual(0, fixtures.Length);
    AssertLogged($"{nameof(NullForTheConstructor)}..ctor");
  }

  private static void AssertLogged(string method)
  {
    Assert.IsTrue(Log.Messages.Any(message => message.text.Contains(method) &&
      Regex.IsMatch(message.text, NullArgumentsLogged)));
  }

  private static ITestFixture[] Register(params Type[] types)
  {
    TestFixtureManager manager = new();
    foreach (Type type in types)
    {
      Assert.IsTrue(((IDevTool)manager).TryRegisterType(type));
    }
    return manager.TestFixtures.ToArray();
  }

  // The classes with [Parameters(null)] have no [TestFixture], so that the game doesn't log their errors at startup.
#pragma warning disable DT0008
  private class NullForAMethod
  {
    public bool isSetUp;

    [Test]
    public void Before()
    {
    }

    [Test]
    public void NullArguments([Parameters(null)] string text)
    {
    }

    [SetUp]
    public void SetUp()
    {
      isSetUp = true;
    }

    [Test]
    public void After()
    {
    }
  }

  private class NullForTheConstructor
  {
    public NullForTheConstructor([Parameters(null)] string text)
    {
    }
  }
#pragma warning restore DT0008

  private sealed class PlainValue;

  [TestFixture(TestType.MainMenu)]
  private class SameTextFixture
  {
    public static readonly object[] Values = [new PlainValue(), new PlainValue()];

    private readonly object value;

    public SameTextFixture([ParametersSource(nameof(Values))] object value)
    {
      this.value = value;
    }

    [Test]
    private void ReceivesItsArgument()
    {
      Assert.IsTrue(Values.Contains(value));
    }

    [Test]
    private void LabelIsNumberedWhenRepeated()
    {
      int index = Array.IndexOf(Values, value);
      string suffix = index == 0 ? "" : $"#{index + 1}";
      Assert.AreEqual($"{nameof(SameTextFixture)}({value}){suffix}", Test.Current.Parent.Label);
    }
  }

  private static class OuterA
  {
    [TestFixture(TestType.MainMenu)]
    internal class SameName
    {
      [Test]
      private void Runs()
      {
      }
    }
  }

  private static class OuterB
  {
    [TestFixture(TestType.MainMenu)]
    internal class SameName
    {
      [Test]
      private void Runs()
      {
      }
    }
  }
}
