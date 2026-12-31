using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using DevTools.Testing;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Logging;
using Xunit;

namespace DevTools.TestAdapter.Tests
{
  /// <summary>
  /// Discovery from the test assembly itself, without a manifest from the game.
  /// </summary>
  public sealed class TestDiscovererTests : IDisposable
  {
    private const string ConfigHome = "XDG_CONFIG_HOME";

    // As long as the name of the assembly that it replaces
    private const string MissingAssembly = "Microsoft.VisualStudio.TestPlatform.ObjectGone!";

    private static readonly string EnumTest =
      $"{typeof(SampleFixture).FullName}.{nameof(SampleFixture.EnumFromAnotherAssembly)}";

    private static readonly string GenericTest =
      $"{typeof(SampleFixture).FullName}.{nameof(SampleFixture.GenericTypeFromAnotherAssembly)}";

    private readonly string configHomeBefore = Environment.GetEnvironmentVariable(ConfigHome);
    private readonly DirectoryInfo configHome = Directory.CreateTempSubdirectory();

    public TestDiscovererTests()
    {
      // On Linux, where the adapter looks for the manifest.
      Environment.SetEnvironmentVariable(ConfigHome, configHome.FullName);
    }

    public void Dispose()
    {
      Environment.SetEnvironmentVariable(ConfigHome, configHomeBefore);
      configHome.Delete(recursive: true);
    }

    // The game selects tests by the display names that the adapter puts in the test list.
    [Theory]
    [InlineData(nameof(SampleFixture.Plain), "")]
    [InlineData(nameof(SampleFixture.OneParameter), "(1)", "(2)")]
    [InlineData(nameof(SampleFixture.Cases), "(1,text)", "(2,)")]
    [InlineData(nameof(SampleFixture.CaseWithoutArguments), "")]
    [InlineData(nameof(SampleFixture.CaseWithNullForItsArguments))]
    [InlineData(nameof(SampleFixture.EnumParameter), "(Red)", "(Red, Blue)", "(8)")]
    [InlineData(nameof(SampleFixture.EnumCases), "(Second,Red)", "(7,None)")]
    [InlineData(nameof(SampleFixture.EnumFromAnotherAssembly), "(Failed)")]
    [InlineData(nameof(SampleFixture.ArrayParameter), "(System.Int32[])")]
    [InlineData(nameof(SampleFixture.ArrayCase),
      "(System.String[],DevTools.TestAdapter.Tests.TestDiscovererTests+Order[])")]
    [InlineData(nameof(SampleFixture.TypeCase), "(DevTools.TestAdapter.Tests.TestDiscovererTests+Order)")]
    [InlineData(nameof(SampleFixture.NoParameterValues), "")]
    [InlineData(nameof(SampleFixture.NullForParameters))]
    [InlineData(nameof(SampleFixture.SeveralParameters), "")]
    [InlineData(nameof(SampleFixture.ParameterWithoutAttribute), "")]
    public void TestsHaveTheNamesThatTheGameGivesThem(string method, params string[] arguments)
    {
      string prefix = $"{typeof(SampleFixture).FullName}.{method}";
      List<TestCase> tests = Discover().Where(test => test.DisplayName.Split('(')[0] == prefix).ToList();

      Assert.Equal(arguments.Select(argument => prefix + argument), tests.Select(test => test.DisplayName));
      Assert.Equal(arguments.Select(argument => prefix + argument), tests.Select(test => test.FullyQualifiedName));
    }

    [Theory]
    [InlineData(typeof(FixtureWithArguments), "(1)", "(2)", "(1)#2")]
    [InlineData(typeof(FixtureWithEnumArgument), "(Second)")]
    [InlineData(typeof(FixtureWithSeveralParameters), "")]
    [InlineData(typeof(FixtureWithoutParameterAttribute), "")]
    [InlineData(typeof(FixtureWithSource))]
    [InlineData(typeof(FixtureWithNullForItsParameters))]
    [InlineData(typeof(FixtureWithTwoConstructors))]
    public void FixturesHaveTheNamesThatTheGameGivesThem(Type fixture, params string[] arguments)
    {
      IEnumerable<string> names = Discover().Select(test => test.DisplayName)
        .Where(name => name.StartsWith(fixture.FullName!, StringComparison.Ordinal));

      Assert.Equal(arguments.Select(argument => $"{fixture.FullName}{argument}.Plain"), names);
    }

    // The game writes a type as reflection does, which puts other brackets around type arguments than Cecil.
    [Fact]
    public void GenericTypesAreWrittenAsReflectionWritesThem()
    {
      Type[] types =
      [
        typeof(List<int>), typeof(Dictionary<string, List<Order>>), typeof(List<int>[]), typeof(List<int[,]>),
        typeof(Generic<int>.Nested<string>), typeof(List<>), typeof(Dictionary<,>), typeof(Generic<>.Nested<>),
        typeof(Generic<>.Plain)
      ];
      string prefix = $"{typeof(SampleFixture).FullName}.{nameof(SampleFixture.GenericTypes)}(";

      IEnumerable<string> names = Discover().Select(test => test.DisplayName)
        .Where(name => name.StartsWith(prefix, StringComparison.Ordinal));

      Assert.Equal(types.Select(type => $"{prefix}{type})"), names);
    }

    // The game takes the tests and attributes that a type inherits, but no private or static methods.
    [Theory]
    [InlineData(typeof(BaseFixture))]
    [InlineData(typeof(DerivedFixture), "Abstract", "Case(1)", "Case(2)", "Inherited", "Overridden", "Parameter(1)")]
    [InlineData(typeof(FixtureWithGenericBase), "Generic(1)", "GenericInherited")]
    [InlineData(typeof(FixtureWithDisabledBase))]
    public void FixturesHaveTheTestsThatTheyInherit(Type fixture, params string[] tests)
    {
      IEnumerable<string> names = Discover().Select(test => test.DisplayName)
        .Where(name => name.StartsWith($"{fixture.FullName}.", StringComparison.Ordinal));

      Assert.Equal(tests.Select(test => $"{fixture.FullName}.{test}"), names.Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(typeof(FixtureWithSource), ".ctor")]
    [InlineData(typeof(SampleFixture), nameof(SampleFixture.SourceParameter))]
    [InlineData(typeof(SampleFixture), nameof(SampleFixture.DefsParameter))]
    public void TestsWhoseArgumentsOnlyTheGameKnowsAreReported(Type fixture, string method)
    {
      Logger logger = new();

      Discover(typeof(SampleFixture).Assembly.Location, logger);

      Assert.Single(logger.Warnings, warning => warning.Contains($"{fixture.FullName}.{method} "));
    }

    [Theory]
    [InlineData(typeof(FixtureWithNullForItsParameters), ".ctor", nameof(ParametersAttribute))]
    [InlineData(typeof(SampleFixture), nameof(SampleFixture.CaseWithNullForItsArguments), nameof(TestCaseAttribute))]
    [InlineData(typeof(SampleFixture), nameof(SampleFixture.NullForParameters), nameof(ParametersAttribute))]
    public void TestsWithNullForTheirArgumentsAreReportedAsSuch(Type fixture, string method, string attribute)
    {
      Logger logger = new();

      Discover(typeof(SampleFixture).Assembly.Location, logger);

      string warning = Assert.Single(logger.Warnings, warning => warning.Contains($"{fixture.FullName}.{method} "));
      Assert.EndsWith($"because the argument array of {attribute} is null.", warning);
    }

    // An enum's names and size, and the names of a generic type's parameters, are in its assembly, which can be the
    // game's or a mod's and not be next to the tests.
    [Fact]
    public void OnlyTestsThatNeedAMissingAssemblyAreLeftOut()
    {
      string source = WriteTestsReferencing(MissingAssembly);
      Logger logger = new();

      List<string> names = Discover(source, logger).Select(test => test.DisplayName).ToList();

      Assert.Equal(
        Discover().Select(test => test.DisplayName)
          .Where(name => name != $"{EnumTest}(Failed)" && name != $"{GenericTest}({typeof(LazyPropertyValue<>)})"),
        names);
      Assert.Single(logger.Warnings, warning => warning.Contains(EnumTest));
      Assert.Single(logger.Warnings, warning => warning.Contains(GenericTest));
    }

    [Fact]
    public void AFixtureWhoseBaseTypeIsMissingKeepsItsOwnTests()
    {
      string source = WriteTestsReferencing(MissingAssembly);
      Logger logger = new();

      IEnumerable<string> names = Discover(source, logger).Select(test => test.DisplayName);

      Assert.Contains($"{typeof(FixtureWithForeignBase).FullName}.Plain", names);
      Assert.Single(logger.Warnings, warning => warning.Contains($"{typeof(FixtureWithForeignBase).FullName} inherits"));
    }

    [Theory]
    [InlineData("game")]
    [InlineData("tests")]
    public void EnumsAreFoundNextToTheGameAndTheTests(string folder)
    {
      string source = WriteTestsReferencing(MissingAssembly);
      string exePath = Path.Combine(configHome.CreateSubdirectory("game").FullName, "RimWorld");
      File.WriteAllText(exePath, "");
      File.Copy(typeof(TestOutcome).Assembly.Location,
        Path.Combine(configHome.FullName, folder, $"{MissingAssembly}.dll"));

      IEnumerable<string> names = Discover(source, new Logger(), exePath).Select(test => test.DisplayName);

      Assert.Contains($"{EnumTest}(Failed)", names);
    }

    /// <returns>
    /// The path of a copy of this assembly, whose references to the assembly of
    /// <see cref="TestOutcome"/> name another one.
    /// </returns>
    private string WriteTestsReferencing(string assembly)
    {
      string name = typeof(TestOutcome).Assembly.GetName().Name;
      string contents = Encoding.Latin1.GetString(File.ReadAllBytes(typeof(SampleFixture).Assembly.Location));
      // An attribute's enum has its assembly's full name, and the assembly's list of references only the short one
      foreach (string end in new[] { ", Version", "\0" })
      {
        Assert.Contains(name + end, contents);
        contents = contents.Replace(name + end, assembly + end);
      }
      string source = Path.Combine(configHome.CreateSubdirectory("tests").FullName, "Tests.dll");
      File.WriteAllBytes(source, Encoding.Latin1.GetBytes(contents));
      return source;
    }

    private static List<TestCase> Discover()
    {
      return Discover(typeof(SampleFixture).Assembly.Location, new Logger());
    }

    private static List<TestCase> Discover(string source, Logger logger, string exePath = null)
    {
      Sink sink = new();
      ITestDiscoverer discoverer = new TestDiscoverer();
      discoverer.DiscoverTests([source], new Context(exePath ?? StandInGame.ExePath), logger, sink);
      return sink.Tests;
    }

    private enum Order
    {
      First,
      Second
    }

    [Flags]
    private enum Colors : byte
    {
      None = 0,
      Red = 1,
      Blue = 2
    }

    private sealed class Generic<TOuter>
    {
      public sealed class Nested<TInner>;

      public sealed class Plain;
    }

    [TestFixture]
    private sealed class SampleFixture
    {
      [Test]
      public void Plain()
      {
      }

      [Test]
      public void OneParameter([Parameters(1, 2)] int number)
      {
      }

      [TestCase(1, "text")]
      [TestCase(2, null)]
      public void Cases(int number, string text)
      {
      }

      [TestCase]
      public void CaseWithoutArguments()
      {
      }

      [TestCase(null)]
      public void CaseWithNullForItsArguments()
      {
      }

      [Test]
      public void EnumParameter([Parameters(Colors.Red, Colors.Red | Colors.Blue, (Colors)8)] Colors colors)
      {
      }

      [TestCase(Order.Second, Colors.Red)]
      [TestCase((Order)7, Colors.None)]
      public void EnumCases(Order order, Colors colors)
      {
      }

      [TestCase(TestOutcome.Failed)]
      public void EnumFromAnotherAssembly(TestOutcome outcome)
      {
      }

      [Test]
      public void ArrayParameter([Parameters(new[] { 1, 2 })] int[] numbers)
      {
      }

      [TestCase(new[] { "a" }, new[] { Order.First })]
      public void ArrayCase(string[] texts, Order[] orders)
      {
      }

      [TestCase(typeof(Order))]
      public void TypeCase(Type type)
      {
      }

      [Test]
      public void GenericTypes([Parameters(typeof(List<int>), typeof(Dictionary<string, List<Order>>),
        typeof(List<int>[]), typeof(List<int[,]>), typeof(Generic<int>.Nested<string>), typeof(List<>),
        typeof(Dictionary<,>), typeof(Generic<>.Nested<>), typeof(Generic<>.Plain))] Type type)
      {
      }

      [TestCase(typeof(LazyPropertyValue<>))]
      public void GenericTypeFromAnotherAssembly(Type type)
      {
      }

      [Test]
      public void NoParameterValues([Parameters] int number)
      {
      }

      [Test]
      public void NullForParameters([Parameters(null)] string text)
      {
      }

      [Test]
      public void SeveralParameters([Parameters(1)] int first, [Parameters(2)] int second)
      {
      }

      [Test]
      public void ParameterWithoutAttribute(int number)
      {
      }

      [Test]
      public void SourceParameter([ParametersSource("Numbers")] int number)
      {
      }

      [Test]
      public void DefsParameter([DefsSource] object def)
      {
      }
    }

    // The public constructor keeps only its being abstract from making it a fixture.
    [TestFixture]
    private abstract class BaseFixture
    {
      public BaseFixture()
      {
      }

      [Test]
      protected void Inherited()
      {
      }

      [Test]
      public virtual void Overridden()
      {
      }

      [Test]
      public abstract void Abstract();

      [Test]
      public virtual void Parameter([Parameters(1)] int number)
      {
      }

      [TestCase(1)]
      public virtual void Case(int number)
      {
      }

      [Test]
      public static void Static()
      {
      }

      [Test]
      private void Private()
      {
      }
    }

    private sealed class DerivedFixture : BaseFixture
    {
      [Test]
      public override void Overridden()
      {
      }

      public override void Abstract()
      {
      }

      public override void Parameter(int number)
      {
      }

      [TestCase(2)]
      public override void Case(int number)
      {
      }
    }

    private abstract class GenericBase<T>
    {
      [Test]
      public void GenericInherited()
      {
      }

      [TestCase(1)]
      public virtual void Generic(T value)
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithGenericBase : GenericBase<int>
    {
      public override void Generic(int value)
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithForeignBase : TestObject
    {
      [Test]
      public void Plain()
      {
      }
    }

    [Disabled]
    private abstract class DisabledBase
    {
      [Test]
      public void Inherited()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithDisabledBase : DisabledBase;

#pragma warning disable CS9113 // The fixtures are never created
    [TestFixture]
    private sealed class FixtureWithArguments([Parameters(1, 2, 1)] int number)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithEnumArgument([Parameters(Order.Second)] Order order)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithSeveralParameters([Parameters(1)] int first, [Parameters(2)] int second)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithoutParameterAttribute(int number)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithSource([ParametersSource("Numbers")] int number)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithNullForItsParameters([Parameters(null)] string text)
    {
      [Test]
      public void Plain()
      {
      }
    }

    [TestFixture]
    private sealed class FixtureWithTwoConstructors(int number)
    {
      public FixtureWithTwoConstructors() : this(1)
      {
      }

      [Test]
      public void Plain()
      {
      }
    }
#pragma warning restore CS9113

    private sealed class Sink : ITestCaseDiscoverySink
    {
      public List<TestCase> Tests { get; } = [];

      public void SendTestCase(TestCase discoveredTest)
      {
        Tests.Add(discoveredTest);
      }
    }

    private sealed class Logger : IMessageLogger
    {
      public List<string> Warnings { get; } = [];

      public void SendMessage(TestMessageLevel testMessageLevel, string message)
      {
        if (testMessageLevel is TestMessageLevel.Warning)
        {
          Warnings.Add(message);
        }
      }
    }

    private sealed class Context(string exePath) : IDiscoveryContext, IRunSettings
    {
      public IRunSettings RunSettings => this;

      public string SettingsXml => $"""
        <RunSettings>
          <TestRunParameters>
            <Parameter name="DevTools.PackageId" value="author.mod" />
            <Parameter name="DevTools.RimWorldExePath" value="{exePath}" />
            <Parameter name="DevTools.AutoRecacheOnBuild" value="false" />
          </TestRunParameters>
        </RunSettings>
        """;

      public ISettingsProvider GetSettings(string settingsName)
      {
        return null;
      }
    }
  }
}

// Stand-ins for DevTools' attributes, which the adapter finds by name. DevTools.dll itself needs the game.
namespace DevTools.Testing
{
  internal sealed class TestFixtureAttribute : Attribute;

  internal sealed class TestAttribute : Attribute;

  internal sealed class DisabledAttribute : Attribute;

  [AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
  internal sealed class TestCaseAttribute(params object[] args) : Attribute
  {
    public object[] Arguments { get; } = args;
  }

  [AttributeUsage(AttributeTargets.Parameter)]
  internal sealed class ParametersAttribute(params object[] args) : Attribute
  {
    public object[] Arguments { get; } = args;
  }

  [AttributeUsage(AttributeTargets.Parameter)]
  internal sealed class ParametersSourceAttribute(string name) : Attribute
  {
    public string Name { get; } = name;
  }

  [AttributeUsage(AttributeTargets.Parameter)]
  internal sealed class DefsSourceAttribute(params string[] packageIds) : Attribute
  {
    public string[] OnlyFromMods { get; } = packageIds;
  }
}
