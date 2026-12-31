using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestPlatform.ObjectModel;
using Microsoft.VisualStudio.TestPlatform.ObjectModel.Adapter;

namespace DevTools.TestAdapter;

internal sealed class TestSession : IDisposable
{
  private const string TestListFileName = "DevTools_TestList-{0}.txt";
  private const int GracePeriodMs = 2000;

  private readonly RunSettings settings;
  private readonly string packageId;
  private readonly IRunContext runContext;
  private readonly ProcessStartInfo startInfo;

  private readonly List<string> arguments = [];
  private readonly Dictionary<string, TestCase> testsByName = [];
  private readonly Dictionary<string, string> sourcesByFileName = [];
  private Process process;
  private CancellationTokenSource cts;
  
  private event Action OnSessionEnd;

  public TestSession(RunSettings settings, IRunContext runContext)
  {
    this.settings = settings;
    packageId = settings.PackageId;
    this.runContext = runContext;
    startInfo = new ProcessStartInfo
    {
      FileName = settings.ExePath,
      WorkingDirectory = Path.GetDirectoryName(settings.ExePath)!,
      UseShellExecute = true,
      CreateNoWindow = settings.Mode is RunSettings.WindowMode.NoWindow or RunSettings.WindowMode.Headless,
      WindowStyle = settings.Mode is RunSettings.WindowMode.Minimized ?
        ProcessWindowStyle.Minimized :
        ProcessWindowStyle.Normal
    };
  }

  public Guid SessionId { get; } = Guid.NewGuid();

  public void LoadTests(IEnumerable<TestCase> tests)
  {
    testsByName.Clear();
    string tempFile = Path.Combine(Path.GetTempPath(), string.Format(TestListFileName, SessionId));
    using var stream = File.CreateText(tempFile);
    foreach (TestCase test in tests)
    {
      stream.WriteLine(test.DisplayName);
      testsByName[test.DisplayName] = test;
      AddSource(test.Source);
    }
    arguments.Add($"--test-file {tempFile}");
    OnSessionEnd += () => File.Delete(tempFile);
  }

  /// <summary>
  /// Adds a test assembly of this run. The game loads its own copy of it, but an IDE drops results from that path.
  /// </summary>
  public void AddSource(string source)
  {
    sourcesByFileName[Path.GetFileName(source)] = source;
  }

  public void AddArg(string arg)
  {
    arguments.Add(arg);
  }

  public void Run(IFrameworkHandle handle)
  {
    RunAsync(handle).GetAwaiter().GetResult();
  }

  public async Task RunAsync(IFrameworkHandle handle)
  {
    cts = new CancellationTokenSource();
    using TcpListener listener = new(IPAddress.Loopback, port: 0);
    listener.Start();

    string sessionId = SessionId.ToString();
    int port = ((IPEndPoint)listener.LocalEndpoint).Port;
    string args = GetCommandLineArgs(port, sessionId);
    if (runContext.IsBeingDebugged)
    {
      int pid = handle.LaunchProcessWithDebuggerAttached(startInfo.FileName, startInfo.WorkingDirectory, arguments: args,
        environmentVariables: null);
      process = Process.GetProcessById(pid);
    }
    else
    {
      if (process != null)
        throw new InvalidOperationException("Trying to launch session while one is already ongoing.");

      startInfo.Arguments = args;
      process = Process.Start(startInfo);
    }

    if (process is null)
    {
      await Console.Error.WriteLineAsync("Unable to start process");
      return;
    }

    using TcpClient client = await AcceptGameAsync(listener);
    using StreamReader reader = new(client.GetStream());
    List<string> receivedNames = [];
    bool complete = false;
    while (await ReadLineAsync(reader) is { } payload)
    {
      var testEvent = JsonSerializer.Deserialize<TestMessage>(payload);
      if (testEvent.SessionId != sessionId)
        throw new InvalidOperationException("Receiving data from wrong session id.");

      if (testEvent.MessageType is MessageType.SessionComplete)
      {
        complete = true;
        break;
      }

      if (!testsByName.TryGetValue(testEvent.FullName, out TestCase testCase))
      {
        string source = sourcesByFileName.GetValueOrDefault(Path.GetFileName(testEvent.Source) ?? "", testEvent.Source);
        // A failed fixture has a result of its own, sent after its tests'. An IDE takes the last part of a name for the
        // test and the rest for its class, so the fixture's result is named like a test in it.
        bool isFixture = receivedNames.Exists(name => name.StartsWith($"{testEvent.FullName}.", StringComparison.Ordinal));
        string fullName = isFixture ? $"{testEvent.FullName}.{testEvent.Name}" : testEvent.FullName;
        testCase = new TestCase(fullName, new Uri(AdapterInfo.ExecutorUri), source)
        {
          DisplayName = testEvent.Name
        };
      }
      receivedNames.Add(testEvent.FullName);
      handle.RecordResult(ToTestResult(testEvent, testCase));
    }
    if (!complete)
    {
      // A crashed game loses its connection before its process has ended.
      await Task.WhenAny(process.WaitForExitAsync(cts.Token), Task.Delay(GracePeriodMs, cts.Token));
      cts.Token.ThrowIfCancellationRequested();
      throw new InvalidOperationException(process.HasExited
        ? $"RimWorld exited{ExitCodeText()} before all tests had finished."
        : "RimWorld closed its connection to the test adapter before all tests had finished.");
    }
    await process.WaitForExitAsync(cts.Token);
  }

  private async Task<TcpClient> AcceptGameAsync(TcpListener listener)
  {
    Task<TcpClient> accept = listener.AcceptTcpClientAsync(cts.Token).AsTask();
    await Task.WhenAny(accept, process.WaitForExitAsync(cts.Token));
    // A game that connected right before it exited can have its exit noticed first.
    if (await Task.WhenAny(accept, Task.Delay(GracePeriodMs, cts.Token)) == accept)
      return await accept;

    cts.Token.ThrowIfCancellationRequested();
    throw new InvalidOperationException($"RimWorld exited{ExitCodeText()} before it connected to the test adapter.");
  }

  /// <returns>Null at the end of the connection, whether the game closed it or crashed.</returns>
  private async Task<string> ReadLineAsync(StreamReader reader)
  {
    try
    {
      return await reader.ReadLineAsync(cts.Token);
    }
    catch (IOException)
    {
      return null;
    }
  }

  private string ExitCodeText()
  {
    // Only available for a process that this one started, which the debugger's isn't.
    return runContext.IsBeingDebugged ? "" : $" with code {process.ExitCode}";
  }

  private static TestResult ToTestResult(TestMessage testEvent, TestCase testCase)
  {
    TestOutcome outcome = testEvent.Status switch
    {
      Status.Passed => TestOutcome.Passed,
      Status.Failed => TestOutcome.Failed,
      Status.Skipped or Status.Canceled => TestOutcome.Skipped,
      _ => throw new NotImplementedException(testEvent.Status.ToString())
    };
    return new TestResult(testCase)
    {
      Outcome = outcome,
      Duration = TimeSpan.FromMilliseconds(testEvent.Duration),
      ErrorMessage = testEvent.Message,
      ErrorStackTrace = testEvent.StackTrace
    };
  }

  private string GetCommandLineArgs(int port, string sessionId)
  {
    StringBuilder argBuilder = new();
    argBuilder.Append($" --pid \"{packageId}\"");
    argBuilder.Append(" --test");
    argBuilder.Append($" --port {port} --session {sessionId}");
    argBuilder.Append(" --exit");
    switch (settings.Mode)
    {
      case RunSettings.WindowMode.NoWindow:
        argBuilder.Append(" -NoWindow --no-audio");
        break;
      case RunSettings.WindowMode.Headless:
        argBuilder.Append(" -Headless");
        break;
      case RunSettings.WindowMode.Minimized:
      case RunSettings.WindowMode.Windowed:
        break;
    }
    return $"{argBuilder} {string.Join(" ", arguments)}";
  }

  public void Stop()
  {
    if (process is not { HasExited: false })
      return;

    cts.Cancel();
  }

  public void Kill()
  {
    if (process is not { HasExited: false })
      return;

    const int KillTimeOutMs = 10000; // ms

    process.Kill();
    if (!process.WaitForExit(KillTimeOutMs))
    {
      Console.Error.WriteLine("Failed to kill process, it may be orphaned.");
    }
  }

  public void Dispose()
  {
    if (process is { HasExited: false })
    {
      Kill();
    }
    OnSessionEnd?.Invoke();
    cts?.Dispose();
    cts = null;
    process?.Dispose();
    process = null;
  }
}
