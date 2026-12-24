// Licensed under the MIT Licence. See LICENCE at the repository root.

using System;
using NUnit.Framework;
using osu.Framework.Latency;
using osu.Framework.Platform.Windows;

namespace osu.Framework.Tests.Latency
{
    [TestFixture]
    public class MultimediaSchedulingTest
    {
        [TestCase(LatencyMode.Stock, true)]
        [TestCase(LatencyMode.NativeInput, true)]
        [TestCase(LatencyMode.MultimediaScheduling, false)]
        public void SkipsNativeCalls(LatencyMode mode, bool windows)
        {
            var avrt = new FakeAvrt();
            using var scope = MultimediaScheduling.TryEnter(mode, windows, avrt);
            Assert.That(scope, Is.Null);
            Assert.That(avrt.Registrations, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void ScopedRegistration(bool missingRevert)
        {
            var avrt = new FakeAvrt { MissingRevert = missingRevert };
            using var scope = MultimediaScheduling.TryEnter(LatencyMode.NativeInput | LatencyMode.MultimediaScheduling, true, avrt);
            Assert.That(scope, Is.Not.Null);
            Assert.That(avrt.Registrations, Is.EqualTo(1));
            Assert.That(avrt.PriorityRequests, Is.EqualTo(1));
            Assert.That(avrt.Reverts, Is.Zero);

            scope!.Dispose();
            scope.Dispose();
            Assert.That(avrt.Reverts, Is.EqualTo(1));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void RegistrationUnavailable(bool missingLibrary)
        {
            var avrt = new FakeAvrt { Handle = 0, MissingLibrary = missingLibrary };
            using var scope = MultimediaScheduling.TryEnter(LatencyMode.MultimediaScheduling, true, avrt);
            Assert.That(scope, Is.Null);
            Assert.That(avrt.PriorityRequests, Is.Zero);
            Assert.That(avrt.Reverts, Is.Zero);
        }

        [TestCase(false)]
        [TestCase(true)]
        public void PriorityFailureRevertsImmediately(bool missingEntryPoint)
        {
            var avrt = new FakeAvrt { PriorityAccepted = false, MissingPriority = missingEntryPoint };
            using var scope = MultimediaScheduling.TryEnter(LatencyMode.MultimediaScheduling, true, avrt);
            Assert.That(scope, Is.Null);
            Assert.That(avrt.Reverts, Is.EqualTo(1));
        }

        private sealed class FakeAvrt : MultimediaScheduling.IAvrt
        {
            public nint Handle = 42;
            public bool MissingLibrary;
            public bool MissingPriority;
            public bool MissingRevert;
            public bool PriorityAccepted = true;
            public int Registrations;
            public int PriorityRequests;
            public int Reverts;
            private int thread;

            public nint Register(string task, ref uint index)
            {
                Registrations++;
                Assert.That(task, Is.EqualTo("Games"));
                Assert.That(index, Is.Zero);
                thread = Environment.CurrentManagedThreadId;
                if (MissingLibrary)
                    throw new DllNotFoundException();

                return Handle;
            }

            public bool SetPriority(nint handle, int priority)
            {
                PriorityRequests++;
                Assert.That(handle, Is.EqualTo(Handle));
                Assert.That(priority, Is.EqualTo(1));
                if (MissingPriority)
                    throw new EntryPointNotFoundException();

                return PriorityAccepted;
            }

            public void Revert(nint handle)
            {
                Reverts++;
                Assert.That(handle, Is.EqualTo(Handle));
                Assert.That(Environment.CurrentManagedThreadId, Is.EqualTo(thread));
                if (MissingRevert)
                    throw new EntryPointNotFoundException();
            }
        }
    }
}
