using System;
using DevTools.Testing;
using UnityEngine;
using UnityEngine.Assertions;
using Verse;

namespace DevTools.Tests;

[TestFixture(TestType.MainMenu)]
internal class Test_LogWatcher
{
  private const string LoggedText = "Logged on purpose";

  [Test]
  private void LoggedExceptionFailsTheTest()
  {
    Assert.AreEqual(Status.Failed, StatusAfter(LogException));
  }

  [Test, ErrorsAllowed(LoggedText)]
  private void LoggedExceptionCanBeAllowed()
  {
    Assert.AreNotEqual(Status.Failed, StatusAfter(LogException, Test.Current.TestCase));
  }

  [Test]
  private void VerifiedLogsDoNotFailWhatRunsNext()
  {
    Test.ResultSnapshot resultsBefore = new(Test.Current);
    Status verified;
    Status disposed;
    try
    {
      using (LogWatcher watcher = new(new TestConfig()))
      {
        Log.Warning(LoggedText);
        watcher.Verify();
        verified = Test.Current.Status;
        resultsBefore.Restore();
      }
      disposed = Test.Current.Status;
    }
    finally
    {
      resultsBefore.Restore();
    }
    Assert.AreEqual(Status.Failed, verified);
    Assert.AreNotEqual(Status.Failed, disposed);
  }

  private static void LogException()
  {
    Debug.LogException(new InvalidOperationException(LoggedText));
  }

  /// <summary>
  /// The status that a watcher gives the current test for what <paramref name="action"/> logs. The test's own
  /// results are left as they were.
  /// </summary>
  private static Status StatusAfter(Action action, params ITestCase[] scopes)
  {
    Test.ResultSnapshot resultsBefore = new(Test.Current);
    try
    {
      using (new LogWatcher(new TestConfig(), scopes))
      {
        action();
      }
      return Test.Current.Status;
    }
    finally
    {
      resultsBefore.Restore();
    }
  }
}
