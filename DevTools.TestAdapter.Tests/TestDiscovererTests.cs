using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    public void TestsHaveTheNamesThatTheGameGivesThem(string method, params string[] arguments)
    {
      string prefix = $"{typeof(SampleFixture).FullName}.{method}";
      List<TestCase> tests = Discover().Where(test => test.DisplayName.Split('(')[0] == prefix).ToList();

      Assert.Equal(arguments.Select(argument => prefix + argument), tests.Select(test => test.DisplayName));
      Assert.Equal(arguments.Select(argument => prefix + argument), tests.Select(test => test.FullyQualifiedName));
    }

    private static List<TestCase> Discover()
    {
      Sink sink = new();
      ITestDiscoverer discoverer = new TestDiscoverer();
      discoverer.DiscoverTests([typeof(SampleFixture).Assembly.Location], new Context(), new Logger(), sink);
      return sink.Tests;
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
    }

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
      public void SendMessage(TestMessageLevel testMessageLevel, string message)
      {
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
}
