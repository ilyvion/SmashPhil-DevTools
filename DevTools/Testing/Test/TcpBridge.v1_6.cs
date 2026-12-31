#if v1_6
using System;
using System.Diagnostics;
using Verse;

namespace DevTools.Testing;

/// <summary>
/// Stands in for the TCP result stream, which is 1.7 only, so that the code that uses it is the same for both versions.
/// </summary>
internal class TcpBridge : IDisposable
{
  public TcpBridge(int port, string sessionId, Stopwatch stopwatch)
  {
    Log.Warning("Streaming test results over TCP is not supported on RimWorld 1.6.");
  }

  public static string FailureText(ITestGroup group)
  {
    return null;
  }

  public void SendResult(ITestCase testCase, string message = null)
  {
  }

  public void Dispose()
  {
  }
}
#endif
