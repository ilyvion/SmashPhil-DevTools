using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;

namespace DevTools.TestAdapter.Tests;

/// <summary>
/// Takes the game's place when the adapter launches this assembly's executable.
/// </summary>
internal static class StandInGame
{
  public const string BehaviorArg = "--stand-in";
  public const int CrashExitCode = 3;

  public static string ExePath => Path.Combine(AppContext.BaseDirectory,
    typeof(StandInGame).Assembly.GetName().Name + (OperatingSystem.IsWindows() ? ".exe" : ""));

  private static int Main(string[] args)
  {
    var behavior = Enum.Parse<Behavior>(ValueOf(args, BehaviorArg));
    if (behavior is Behavior.CrashBeforeConnecting)
      return CrashExitCode;
    if (behavior is Behavior.NeverConnect)
    {
      Thread.Sleep(Timeout.Infinite);
    }

    string sessionId = ValueOf(args, "--session");
    using (TcpClient client = new())
    {
      client.Connect(IPAddress.Loopback, int.Parse(ValueOf(args, "--port")));
      using StreamWriter writer = new(client.GetStream()) { AutoFlush = true };
      if (behavior is Behavior.CompleteWithFailedFixture)
      {
        // The result after it, Fixture.Test, is then that of a fixture.
        writer.WriteLine(JsonSerializer.Serialize(new TestMessage
        {
          SessionId = sessionId,
          MessageType = MessageType.TestResult,
          Name = "NeverRuns",
          FullName = "Fixture.Test.NeverRuns",
          Status = Status.Skipped,
          Source = "/game/Mods/Mod/Tests.dll"
        }));
      }
      writer.WriteLine(JsonSerializer.Serialize(new TestMessage
      {
        SessionId = sessionId,
        MessageType = MessageType.TestResult,
        Name = "Test",
        FullName = "Fixture.Test",
        Status = Status.Passed,
        Source = "/game/Mods/Mod/Tests.dll"
      }));
      if (behavior is Behavior.CrashDuringTests)
        return CrashExitCode;

      if (behavior is Behavior.Complete or Behavior.CompleteWithFailedFixture)
      {
        writer.WriteLine(JsonSerializer.Serialize(new TestMessage
        {
          SessionId = sessionId,
          MessageType = MessageType.SessionComplete
        }));
      }
    }
    if (behavior is Behavior.DisconnectAndStayOpen)
    {
      Thread.Sleep(Timeout.Infinite);
    }
    return 0;
  }

  private static string ValueOf(string[] args, string name)
  {
    return args[Array.IndexOf(args, name) + 1];
  }

  public enum Behavior
  {
    Complete,
    CompleteWithFailedFixture,
    CrashBeforeConnecting,
    CrashDuringTests,
    DisconnectAndStayOpen,
    NeverConnect
  }
}
