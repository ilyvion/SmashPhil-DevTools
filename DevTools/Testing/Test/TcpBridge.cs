using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace DevTools.Testing;

internal class TcpBridge : IDisposable
{
  private readonly string sessionId;
  private readonly TcpClient client;
  private readonly StreamWriter writer;
  private readonly Stopwatch stopwatch;

  private bool disposed;

  public TcpBridge(int port, string sessionId, Stopwatch stopwatch)
  {
    this.sessionId = sessionId;
    this.stopwatch = stopwatch;
    client = new TcpClient();
    client.Connect(IPAddress.Loopback, port);
    writer = new StreamWriter(client.GetStream()) { AutoFlush = true };
  }

  /// <summary>
  /// The label and message of a failure, of which either can be missing. Null if there is neither.
  /// </summary>
  public static string FailureText(ITestGroup group)
  {
    string text = $"{group.FailLabel}{Environment.NewLine}{group.FailMessage}".Trim();
    return text.Length > 0 ? text : null;
  }

  /// <param name="testCase">Finished or skipped test, or a fixture that failed outside its tests.</param>
  /// <param name="message">Message to send instead of the test case's own failure text.</param>
  public void SendResult(ITestCase testCase, string message = null)
  {
    ITestGroup group = Test.GetEntry(testCase);
    writer.WriteLine(JsonSerializer.Serialize(new TestMessage
    {
      SessionId = sessionId,
      MessageType = MessageType.TestResult,
      Name = testCase.Name,
      FullName = testCase.FullName,
      Status = testCase.Status,
      Duration = group.Duration.ElapsedMilliseconds,
      Message = message ?? FailureText(group),
      StackTrace = group.StackTrace,
      Source = testCase.Module.Source
    }));
  }

  private void Stop()
  {
    writer.WriteLine(JsonSerializer.Serialize(new TestMessage
    {
      SessionId = sessionId,
      MessageType = MessageType.SessionComplete,
      Duration = stopwatch.ElapsedMilliseconds
    }));
  }

  public void Dispose()
  {
    if (disposed)
      return;

    Stop();
    client.Dispose();
    writer.Dispose();
    disposed = true;
  }
}
