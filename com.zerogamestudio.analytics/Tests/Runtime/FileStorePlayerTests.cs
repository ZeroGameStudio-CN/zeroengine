using System;
using System.Collections;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace ZGS.Analytics.Tests.Runtime
{
    public sealed class FileStorePlayerTests
    {
        [UnityTest]
        public IEnumerator IdlePoll_KeepsDirectoryExclusiveAndAcceptsLaterDurableWrites()
        {
            string root = Path.Combine(Application.temporaryCachePath, "zgs-idle-" + Guid.NewGuid().ToString("N"));
            string events = Path.Combine(root, "events");
            string diagnostics = Path.Combine(root, "diagnostics");
            try
            {
                using (var active = Open(events))
                using (var idle = Open(diagnostics))
                {
                    Assert.IsTrue(active.Enqueue("start", "{\"n\":1}", durable: false));
                    active.FlushPersistence();

                    // Cross two one-second empty polls, including a writer with no traffic.
                    // Old Windows IL2CPP builds ran the outer finally on the idle continue.
                    yield return new WaitForSecondsRealtime(2.5f);

                    Assert.Throws<IOException>(() => { using var duplicate = Open(diagnostics); });
                    Assert.IsTrue(idle.Enqueue("diag", "{\"n\":2}", durable: true));
                    Assert.IsTrue(active.Enqueue("next", "{\"n\":3}", durable: true));
                }

                using var restoredEvents = Open(events);
                using var restoredDiagnostics = Open(diagnostics);
                CollectionAssert.AreEqual(new[] { "{\"n\":1}", "{\"n\":3}" }, restoredEvents.GetPendingJsonSnapshot());
                CollectionAssert.AreEqual(new[] { "{\"n\":2}" }, restoredDiagnostics.GetPendingJsonSnapshot());
            }
            finally
            {
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
        }

        private static FileEventQueueStore Open(string path) =>
            new(path, minFreeDiskBytes: 0);
    }
}
