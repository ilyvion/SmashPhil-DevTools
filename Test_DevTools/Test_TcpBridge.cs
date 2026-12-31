using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using DevTools.Testing;
using UnityEngine.Assertions;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
[TestDescription("The test adapter shows only what the result stream sends, so a failure's text has to be in it.")]
internal class Test_TcpBridge
{
  [Test]
  private void SendsTheMessageOfAnException()
  {
    TestMessage message = SentAfter(static () => Test.Fail(new InvalidOperationException("Thrown on purpose")));
    Assert.AreEqual(Status.Failed, message.Status);
    Assert.AreEqual("Thrown on purpose", message.Message);
  }

  [Test]
  private void SendsTheLabelAndTheMessageOfAFailure()
  {
    TestMessage message = SentAfter(static () => Test.Fail("Label", "Details"));
    Assert.AreEqual($"Label{Environment.NewLine}Details", message.Message);
  }

  [Test]
  private void SendsNoMessageForATestThatDidNotFail()
  {
    TestMessage message = SentAfter(static () => { });
    Assert.IsNull(message.Message);
  }

  [TestCase(typeof(Test_FailingFixtures.ConstructorThrows))]
  [TestCase(typeof(Test_FailingFixtures.SettingsThrow))]
  private IEnumerator SendsTheReasonOfAFixtureThatCannotBeCreated(Type failing)
  {
    TcpListener listener = new(IPAddress.Loopback, port: 0);
    listener.Start();
    try
    {
      yield return new SecondRun().Run(TestType.MainMenu, [failing, typeof(Test_FailingFixtures.Passes)],
        ((IPEndPoint)listener.LocalEndpoint).Port);

      Assert.IsTrue(listener.Pending(), "The run has connected");
      using TcpClient client = listener.AcceptTcpClient();
      client.ReceiveTimeout = 5000;
      using StreamReader reader = new(client.GetStream());
      List<string> results = [];
      while (reader.ReadLine() is { } line)
      {
        TestMessage message = JsonSerializer.Deserialize<TestMessage>(line);
        results.Add(message.MessageType is MessageType.TestResult
          ? $"{message.Status} {message.Name}: {message.Message}"
          : message.MessageType.ToString());
      }

      const string test = nameof(Test_FailingFixtures.Passes.Record);
      string[] expected =
      [
        $"Skipped {test}: Fixture is broken",
        $"Failed {failing.Name}: Fixture is broken",
        $"Passed {test}: ",
        nameof(MessageType.SessionComplete)
      ];
      Assert.AreEqual(string.Join("\n", expected), string.Join("\n", results));
    }
    finally
    {
      listener.Stop();
    }
  }

  /// <summary>
  /// What is sent for the current test after <paramref name="action"/>. The failure itself is cleared again.
  /// </summary>
  private static TestMessage SentAfter(Action action)
  {
    TcpListener listener = new(IPAddress.Loopback, port: 0);
    listener.Start();
    try
    {
      using TcpBridge bridge = new(((IPEndPoint)listener.LocalEndpoint).Port, "session", new Stopwatch());
      using TcpClient client = listener.AcceptTcpClient();
      client.ReceiveTimeout = 5000;
      using StreamReader reader = new(client.GetStream());
      action();
      bridge.SendResult(Test.Current.TestCase);
      return JsonSerializer.Deserialize<TestMessage>(reader.ReadLine()!);
    }
    finally
    {
      for (ITestGroup group = Test.Current; group != null; group = group.Parent)
      {
        group.Reset();
      }
      listener.Stop();
    }
  }
}
