// Copyright (C) 2015-2027 The Neo Project.
//
// UT_Logs.cs file belongs to the neo project and is free
// software distributed under the MIT software license, see the
// accompanying file LICENSE in the main directory of the
// repository or http://www.opensource.org/licenses/mit-license.php
// for more details.
//
// Redistribution and use in source and binary forms with or without
// modifications are permitted.

using Akka.Actor;
using Serilog;
using Serilog.Events;
using System;
using System.IO;
using System.Linq;

namespace Neo.Tests
{
    [TestClass]
    public class UT_Logs
    {
        private static readonly string LogPath = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());

        private static ILogger TestLoggerFactory(string source)
        {
            return new LoggerConfiguration()
                .WriteTo.File(
                    path: Path.Combine(LogPath, source, "log-.txt"),
                    fileSizeLimitBytes: 100 * 1024 * 1024, // 100 MiB
                    rollOnFileSizeLimit: true,
                    rollingInterval: RollingInterval.Day,
                    retainedFileCountLimit: 30 // about 1 month
                ).CreateLogger();
        }

        [TestMethod]
        public void TestGetLogger()
        {
            var logger = Logs.GetLogger("test");
            Assert.IsNotNull(logger);
            logger.Information("test");

            var previousFactory = Logs.LoggerFactory;
            try
            {
                Logs.LoggerFactory = TestLoggerFactory;
                logger = Logs.GetLogger("test");
                Assert.IsNotNull(logger);
                logger.Information("test");
                Assert.IsTrue(Directory.EnumerateFiles(Path.Combine(LogPath, "test"), "log-*.txt").Any());

                using var system = ActorSystem.Create(nameof(Logs.LogActor));
                using var inbox = Inbox.Create(system);
                var actor = system.ActorOf(Props.Create<Logs.LogActor>());
                inbox.Send(actor, new Akka.Event.Info("test", typeof(UT_Logs), "forwarded message"));
                // The reply from the same mailbox confirms the preceding event has been processed.
                inbox.Send(actor, new Akka.Event.InitializeLogger(system.EventStream));
                Assert.IsInstanceOfType<Akka.Event.LoggerInitialized>(inbox.Receive(TimeSpan.FromSeconds(5)));

                var logFile = Directory.EnumerateFiles(Path.Combine(LogPath, "Akka"), "log-*.txt").Single();
                using var reader = new StreamReader(File.Open(logFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite));
                Assert.Contains("forwarded message", reader.ReadToEnd());
            }
            finally
            {
                (logger as IDisposable)?.Dispose();
                (Logs.AkkaLogger as IDisposable)?.Dispose();
                (Logs.RuntimeLogger as IDisposable)?.Dispose();
                Logs.LoggerFactory = previousFactory;
                if (Directory.Exists(LogPath)) Directory.Delete(LogPath, true);
            }
        }

        [TestMethod]
        public void TestToLogEventLevel()
        {
            Assert.AreEqual(Logs.LogActor.ToLogEventLevel(Akka.Event.LogLevel.DebugLevel), LogEventLevel.Debug);
            Assert.AreEqual(Logs.LogActor.ToLogEventLevel(Akka.Event.LogLevel.InfoLevel), LogEventLevel.Information);
            Assert.AreEqual(Logs.LogActor.ToLogEventLevel(Akka.Event.LogLevel.WarningLevel), LogEventLevel.Warning);
            Assert.AreEqual(Logs.LogActor.ToLogEventLevel(Akka.Event.LogLevel.ErrorLevel), LogEventLevel.Error);
            Assert.AreEqual(Logs.LogActor.ToLogEventLevel(Akka.Event.LogLevel.ErrorLevel + 1), LogEventLevel.Information);
        }
    }
}
