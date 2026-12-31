using System;
using System.Linq;
using DevTools.Testing;
using UnityEngine.Assertions;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
internal class Test_FixtureRegistration
{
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

  private static ITestFixture[] Register(params Type[] types)
  {
    TestFixtureManager manager = new();
    foreach (Type type in types)
    {
      Assert.IsTrue(((IDevTool)manager).TryRegisterType(type));
    }
    return manager.TestFixtures.ToArray();
  }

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
