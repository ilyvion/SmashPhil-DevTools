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
    [InlineData(nameof(SampleFixture.SeveralParameters), "")]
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
    [InlineData(typeof(FixtureWithSource))]
    [InlineData(typeof(FixtureWithTwoConstructors))]
    public void FixturesHaveTheNamesThatTheGameGivesThem(Type fixture, params string[] arguments)
    {
      IEnumerable<string> names = Discover().Select(test => test.DisplayName)
        .Where(name => name.StartsWith(fixture.FullName!, StringComparison.Ordinal));

      Assert.Equal(arguments.Select(argument => $"{fixture.FullName}{argument}.Plain"), names);
    }

    // An enum's names and size are in its assembly, which can be the game's or a mod's and not be next to the tests.
    [Fact]
    public void OnlyTestsWithAnEnumFromAMissingAssemblyAreLeftOut()
    {
      const string AssemblyName = "TestPlatform.ObjectModel, Version";
      const string MissingName = "TestPlatform.ObjectGone!, Version";
      string contents = Encoding.Latin1.GetString(File.ReadAllBytes(typeof(SampleFixture).Assembly.Location));
      Assert.Contains(AssemblyName, contents);
      string source = Path.Combine(configHome.FullName, "MissingEnum.dll");
      File.WriteAllBytes(source, Encoding.Latin1.GetBytes(contents.Replace(AssemblyName, MissingName)));
      Logger logger = new();

      List<string> names = Discover(source, logger).Select(test => test.DisplayName).ToList();

      string leftOut = $"{typeof(SampleFixture).FullName}.{nameof(SampleFixture.EnumFromAnotherAssembly)}";
      Assert.Equal(Discover().Select(test => test.DisplayName).Where(name => name != $"{leftOut}(Failed)"), names);
      Assert.Contains(leftOut, Assert.Single(logger.Warnings));
    }

    private static List<TestCase> Discover()
    {
      return Discover(typeof(SampleFixture).Assembly.Location, new Logger());
    }

    private static List<TestCase> Discover(string source, Logger logger)
    {
      Sink sink = new();
      ITestDiscoverer discoverer = new TestDiscoverer();
      discoverer.DiscoverTests([source], new Context(), logger, sink);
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
      public void NoParameterValues([Parameters] int number)
      {
      }

      [Test]
      public void SeveralParameters([Parameters(1)] int first, [Parameters(2)] int second)
      {
      }
    }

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
    private sealed class FixtureWithSource([ParametersSource("Numbers")] int number)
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

    private sealed class Context : IDiscoveryContext, IRunSettings
    {
      public IRunSettings RunSettings => this;

      public string SettingsXml => $"""
        <RunSettings>
          <TestRunParameters>
            <Parameter name="DevTools.PackageId" value="author.mod" />
            <Parameter name="DevTools.RimWorldExePath" value="{StandInGame.ExePath}" />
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
}
