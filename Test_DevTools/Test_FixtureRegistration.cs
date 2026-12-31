using System;
using System.Collections;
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
  private const string SourceExceptionLogged = "^Unable to register .*source.* threw an exception";
  private const string MissingSourceLogged = "^Unable to register .*(Parameters|Defs)Source.* (is empty|was not found)";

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

  [ErrorsAllowed(SourceExceptionLogged)]
  [TestCase(nameof(ThrowingSources.FromNullField))]
  [TestCase(nameof(ThrowingSources.FromFieldThatIsNoArray))]
  [TestCase(nameof(ThrowingSources.FromMethodThatThrows))]
  [TestCase(nameof(ThrowingSources.FromIteratorThatThrows))]
  [TestCase(nameof(ThrowingSources.FromMethodThatReturnsNull))]
  [TestCase(nameof(ThrowingSources.FromMethodWithParameters))]
  [TestCase(nameof(ThrowingSources.FromDefsWithFilterThatThrows))]
  [TestCase(nameof(ThrowingSources.FromDefsWithFilterThatReturnsNoBool))]
  [TestCase(nameof(ThrowingSources.FromDefsWithAmbiguousFilter))]
  private void SourceThatThrowsGivesNoArguments(string methodName)
  {
    Assert.IsNull(TestExtensions.ExtractParameters(typeof(ThrowingSources).GetMethod(methodName)));
    AssertLogged($"{nameof(ThrowingSources)}.{methodName}.", SourceExceptionLogged);
  }

  [Test, ErrorsAllowed(SourceExceptionLogged)]
  private void TestsWithSourcesThatThrowAreLeftOutAlone()
  {
    TestFixture fixture = new(new AssemblyModule(GetType().Assembly), typeof(ThrowingSources), TestType.MainMenu);
    fixture.AddFromType(typeof(ThrowingSources));

    string[] names = fixture.TestFunctions.Select(function => function.Name).OrderBy(name => name).ToArray();
    Assert.AreEqual($"{nameof(ThrowingSources.After)},{nameof(ThrowingSources.Before)}", string.Join(",", names));
    ThrowingSources instance = new();
    Assert.IsTrue(((ITestFixture)fixture).SetUp(instance));
    Assert.IsTrue(instance.isSetUp);
  }

  [Test, ErrorsAllowed(SourceExceptionLogged)]
  private void FixtureWithSourceThatThrowsIsNotCreated()
  {
    Type type = typeof(ThrowingSourceForTheConstructor);
    TestFixture[] fixtures = TestExtensions.CreateAllFixtures(
      () => new TestFixture(new AssemblyModule(type.Assembly), type, TestType.MainMenu), type,
      type.GetConstructors()[0]).ToArray();

    Assert.AreEqual(0, fixtures.Length);
    AssertLogged($"{nameof(ThrowingSourceForTheConstructor)}..ctor", SourceExceptionLogged);
  }

  [ErrorsAllowed(MissingSourceLogged)]
  [TestCase(nameof(MissingSources.FromEmptyName))]
  [TestCase(nameof(MissingSources.FromUnknownName))]
  [TestCase(nameof(MissingSources.FromDefsWithEmptyFilterName))]
  [TestCase(nameof(MissingSources.FromDefsWithUnknownFilter))]
  private void SourceThatDoesNotExistGivesNoArguments(string methodName)
  {
    Assert.IsNull(TestExtensions.ExtractParameters(typeof(MissingSources).GetMethod(methodName)));
    AssertLogged($"{nameof(MissingSources)}.{methodName}.", MissingSourceLogged);
  }

  private static void AssertLogged(string method, string pattern = NullArgumentsLogged)
  {
    Assert.IsTrue(Log.Messages.Any(message => message.text.Contains(method) &&
      Regex.IsMatch(message.text, pattern)));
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

  // The classes whose sources throw have no [TestFixture] for the same reason.
#pragma warning disable DT0007, DT0010
  private class ThrowingSources
  {
    public static readonly object[] NullField = null;
    public static readonly object NoArray = new();

    public bool isSetUp;

    public static IEnumerable Throws()
    {
      throw new InvalidOperationException();
    }

    public static IEnumerable ThrowsAfterTheFirst()
    {
      yield return "first";
      throw new InvalidOperationException();
    }

    public static IEnumerable ReturnsNull()
    {
      return null;
    }

    public static IEnumerable HasParameters(int count)
    {
      return new object[count];
    }

    public static bool FilterThrows(Def def)
    {
      throw new InvalidOperationException();
    }

    public static string FilterReturnsNoBool(Def def)
    {
      return def.defName;
    }

    public static bool AmbiguousFilter(Def def)
    {
      return true;
    }

    public static bool AmbiguousFilter(ThingDef def)
    {
      return true;
    }

    [Test]
    public void Before()
    {
    }

    [Test]
    public void FromNullField([ParametersSource(nameof(NullField))] object value)
    {
    }

    [Test]
    public void FromFieldThatIsNoArray([ParametersSource(nameof(NoArray))] object value)
    {
    }

    [Test]
    public void FromMethodThatThrows([ParametersSource(nameof(Throws))] object value)
    {
    }

    [Test]
    public void FromIteratorThatThrows([ParametersSource(nameof(ThrowsAfterTheFirst))] object value)
    {
    }

    [Test]
    public void FromMethodThatReturnsNull([ParametersSource(nameof(ReturnsNull))] object value)
    {
    }

    [Test]
    public void FromMethodWithParameters([ParametersSource(nameof(HasParameters))] object value)
    {
    }

    [Test]
    public void FromDefsWithFilterThatThrows(
      [DefsSource(typeof(ThrowingSources), nameof(FilterThrows))] ThingDef def)
    {
    }

    [Test]
    public void FromDefsWithFilterThatReturnsNoBool(
      [DefsSource(typeof(ThrowingSources), nameof(FilterReturnsNoBool))] ThingDef def)
    {
    }

    [Test]
    public void FromDefsWithAmbiguousFilter(
      [DefsSource(typeof(ThrowingSources), nameof(AmbiguousFilter))] ThingDef def)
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

  private class ThrowingSourceForTheConstructor
  {
    public ThrowingSourceForTheConstructor(
      [ParametersSource(typeof(ThrowingSources), nameof(ThrowingSources.Throws))] object value)
    {
    }
  }

  private class MissingSources
  {
    public void FromEmptyName([ParametersSource("")] object value)
    {
    }

    public void FromUnknownName([ParametersSource("NoSuchMember")] object value)
    {
    }

    public void FromDefsWithEmptyFilterName([DefsSource(typeof(MissingSources), "")] ThingDef def)
    {
    }

    public void FromDefsWithUnknownFilter([DefsSource(typeof(MissingSources), "NoSuchMember")] ThingDef def)
    {
    }
  }
#pragma warning restore DT0007, DT0010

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
