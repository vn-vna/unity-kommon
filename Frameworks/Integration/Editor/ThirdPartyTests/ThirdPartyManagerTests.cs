using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Com.Scheherazade.Common.Integration.Editor.Tests
{
    public sealed class ThirdPartyManagerTests
    {
        [Test]
        public async Task InspectCore_ObservesStatusWithoutStartingOrRetrying()
        {
            using var gate = new AttemptGate();
            var initializer = new Initializer(() => Task.FromException(new Exception("test failure")), gate.Run);
            using var manager = CreateManager(initializer.Invoke);
            Assert.That(manager.InspectFirebaseCore(), Is.EqualTo(FirebaseCoreEditorStatus.NotRequested));
            Assert.That(initializer.Calls, Is.Zero);
            var first = manager.EnsureFirebaseCoreAsync();
            await WaitForCompletion(first);
            Assert.That(first.Exception, Is.Not.Null);
            Assert.That(manager.InspectFirebaseCore(), Is.EqualTo(FirebaseCoreEditorStatus.FailedCanRetry));
            Assert.That(initializer.Calls, Is.EqualTo(1));
            var retry = manager.EnsureFirebaseCoreAsync();
            await gate.WaitForStart();
            Assert.That(manager.InspectFirebaseCore(), Is.EqualTo(FirebaseCoreEditorStatus.Starting));
            gate.Succeed();
            await WithinDeadline(retry);
            Assert.That(manager.InspectFirebaseCore(), Is.EqualTo(FirebaseCoreEditorStatus.Ready));
            manager.Dispose();
            Assert.That(manager.InspectFirebaseCore(), Is.EqualTo(FirebaseCoreEditorStatus.SessionClosed));
            Assert.That(initializer.Calls, Is.EqualTo(2));
        }

        [Test]
        public void NoDemand_DoesNotInitializeEvenOnDispose()
        {
            var initializer = new Initializer(() => Task.CompletedTask);
            using (CreateManager(initializer.Invoke))
            {
                Assert.That(initializer.Calls, Is.Zero);
            }

            Assert.That(initializer.Calls, Is.Zero);
        }

        [Test]
        public async Task PendingRequestsShareOneAttempt_AndSuccessIsReused()
        {
            using var gate = new AttemptGate();
            var initializer = new Initializer(gate.Run);
            using var manager = CreateManager(initializer.Invoke);

            var first = manager.EnsureFirebaseCoreAsync();
            var second = manager.EnsureFirebaseCoreAsync();
            await gate.WaitForStart();
            Assert.That(initializer.Calls, Is.EqualTo(1));
            Assert.That(first.IsCompleted, Is.False);
            Assert.That(second.IsCompleted, Is.False);

            gate.Succeed();
            await WithinDeadline(Task.WhenAll(first, second));
            await WithinDeadline(manager.EnsureFirebaseCoreAsync());
            Assert.That(initializer.Calls, Is.EqualTo(1));
        }

        [TestCase(true, TestName = "SynchronousFault_AllowsOneExplicitRetry")]
        [TestCase(false, TestName = "SynchronousCancellation_AllowsOneExplicitRetry")]
        public async Task SynchronousFailure_AllowsOneExplicitRetry(bool fault)
        {
            var initializer = new Initializer(
                () => throw (fault ? (Exception)new InvalidOperationException("fake init fault") : new OperationCanceledException()),
                () => Task.CompletedTask
            );
            using var manager = CreateManager(initializer.Invoke);

            var first = manager.EnsureFirebaseCoreAsync();
            await AssertInitializerFailure(first, fault);
            Assert.That(initializer.Calls, Is.EqualTo(1), "Failure must not trigger an automatic retry.");

            await WithinDeadline(manager.EnsureFirebaseCoreAsync());
            await WithinDeadline(manager.EnsureFirebaseCoreAsync());
            Assert.That(initializer.Calls, Is.EqualTo(2));
        }

        [TestCase(true, TestName = "DelayedFault_SharedRetryDoesNotOverlapAndIsBounded")]
        [TestCase(false, TestName = "DelayedCancellation_SharedRetryDoesNotOverlapAndIsBounded")]
        public async Task DelayedFailure_SharedRetryDoesNotOverlapAndIsBounded(bool fault)
        {
            using var firstGate = new AttemptGate();
            using var retryGate = new AttemptGate();
            var initializer = new Initializer(firstGate.Run, retryGate.Run);
            using var manager = CreateManager(initializer.Invoke);

            var first = manager.EnsureFirebaseCoreAsync();
            var firstPeer = manager.EnsureFirebaseCoreAsync();
            await firstGate.WaitForStart();
            Assert.That(initializer.Calls, Is.EqualTo(1));
            Assert.That(firstPeer.IsCompleted, Is.False);

            firstGate.Fail(fault);
            await AssertInitializerFailure(first, fault);
            await AssertInitializerFailure(firstPeer, fault);
            Assert.That(initializer.Calls, Is.EqualTo(1), "Retry requires new demand after the failed attempt.");

            var retry = manager.EnsureFirebaseCoreAsync();
            var retryPeer = manager.EnsureFirebaseCoreAsync();
            await retryGate.WaitForStart();
            Assert.That(initializer.Calls, Is.EqualTo(2));
            Assert.That(retry.IsCompleted, Is.False);
            Assert.That(retryPeer.IsCompleted, Is.False);

            retryGate.Fail(fault);
            await AssertInitializerFailure(retry, fault);
            await AssertInitializerFailure(retryPeer, fault);
            await AssertRejected(manager.EnsureFirebaseCoreAsync);
            await AssertRejected(manager.EnsureFirebaseCoreAsync);
            Assert.That(initializer.Calls, Is.EqualTo(2), "The session must not start a third attempt.");
        }

        [Test]
        public async Task NotSupportedFailure_IsCachedWithoutRetry()
        {
            var reason = new NotSupportedException("fake permanently unavailable SDK");
            var initializer = new Initializer(() => Task.FromException(reason), () => Task.CompletedTask);
            using var manager = CreateManager(initializer.Invoke);

            var first = manager.EnsureFirebaseCoreAsync();
            await AssertTerminalFailure(first);
            await AssertTerminalFailure(manager.EnsureFirebaseCoreAsync());
            await AssertTerminalFailure(manager.EnsureFirebaseCoreAsync());
            Assert.That(initializer.Calls, Is.EqualTo(1));

            async Task AssertTerminalFailure(Task request)
            {
                await WaitForCompletion(request);
                Assert.That(request.IsFaulted, Is.True);
                Assert.That(request.Exception?.GetBaseException(), Is.SameAs(reason));
            }
        }

        [Test]
        public async Task DisposeDuringPendingAttempt_LateCompletionCannotPublishSuccess()
        {
            using var gate = new AttemptGate();
            var initializer = new Initializer(gate.Run);
            using var manager = CreateManager(initializer.Invoke);
            var pending = manager.EnsureFirebaseCoreAsync();
            var peer = manager.EnsureFirebaseCoreAsync();
            await gate.WaitForStart();
            Assert.That(pending.IsCompleted, Is.False);

            ((IDisposable)manager).Dispose();
            var rejectedAfterDispose = AssertRejected(manager.EnsureFirebaseCoreAsync);
            gate.Succeed();

            await rejectedAfterDispose;
            await AssertRejected(() => pending);
            await AssertRejected(() => peer);
            await AssertRejected(manager.EnsureFirebaseCoreAsync);
            Assert.That(initializer.Calls, Is.EqualTo(1));
        }

        [Test]
        public async Task FreshManager_StartsItsOwnSessionAfterPreviousSuccess()
        {
            var firstInitializer = new Initializer(() => Task.CompletedTask);
            using (var previous = CreateManager(firstInitializer.Invoke))
            {
                await WithinDeadline(previous.EnsureFirebaseCoreAsync());
                Assert.That(firstInitializer.Calls, Is.EqualTo(1));
            }

            using var gate = new AttemptGate();
            var freshInitializer = new Initializer(gate.Run);
            using var fresh = CreateManager(freshInitializer.Invoke);
            Assert.That(freshInitializer.Calls, Is.Zero);

            var request = fresh.EnsureFirebaseCoreAsync();
            await gate.WaitForStart();
            Assert.That(request.IsCompleted, Is.False, "Must not inherit the previous manager's success.");
            gate.Succeed();
            await WithinDeadline(request);
            Assert.That(freshInitializer.Calls, Is.EqualTo(1));
            Assert.That(firstInitializer.Calls, Is.EqualTo(1));
        }

        private static ThirdPartyManager CreateManager(Func<Task> initialize)
        {
            var constructor = typeof(ThirdPartyManager).GetConstructor(
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                binder: null, types: new[] { typeof(Func<Task>) }, modifiers: null
            );
            Assert.That(constructor, Is.Not.Null, "Expected the injected initializer constructor.");
            return (ThirdPartyManager)constructor.Invoke(new object[] { initialize });
        }

        private static async Task WithinDeadline(Task task)
        {
            await WaitForCompletion(task);
            await task;
        }

        private static async Task WaitForCompletion(Task task)
        {
            using var timeout = new CancellationTokenSource();
            var completed = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(5), timeout.Token));
            timeout.Cancel();
            Assert.That(completed, Is.SameAs(task), "Timed out waiting for the test operation to settle.");
        }

        private static async Task AssertInitializerFailure(Task task, bool fault)
        {
            await WaitForCompletion(task);
            if (!fault && task.IsCanceled) return;

            // The manager may surface initializer cancellation as a fault carrying its reason.
            var reason = task.Exception?.GetBaseException();
            Assert.That(task.IsFaulted, Is.True, "The initializer did not succeed.");
            if (fault)
            {
                Assert.That(reason, Is.TypeOf<InvalidOperationException>());
                Assert.That(reason.Message, Does.StartWith("fake "));
            }
            else
            {
                Assert.That(reason, Is.InstanceOf<OperationCanceledException>());
            }
        }

        private static async Task AssertRejected(Func<Task> request)
        {
            Task task;
            try
            {
                task = request();
            }
            catch (ObjectDisposedException)
            {
                return;
            }

            await WaitForCompletion(task);
            var observedFault = task.Exception;
            Assert.That(task.IsFaulted || task.IsCanceled, Is.True,
                observedFault?.ToString() ?? "Request must not report success.");
        }

        private sealed class AttemptGate : IDisposable
        {
            private readonly TaskCompletionSource<bool> _started =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly TaskCompletionSource<bool> _result =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

            public Task Run()
            {
                _started.TrySetResult(true);
                return _result.Task;
            }

            public Task WaitForStart() => WithinDeadline(_started.Task);
            public void Succeed() => _result.SetResult(true);

            public void Fail(bool fault)
            {
                if (fault)
                {
                    _result.SetException(new InvalidOperationException("fake delayed init fault"));
                }
                else
                {
                    _result.SetCanceled();
                }
            }

            public void Dispose() => _result.TrySetCanceled();
        }

        private sealed class Initializer
        {
            private readonly Func<Task>[] _attempts;
            private int _calls;

            public Initializer(params Func<Task>[] attempts) => _attempts = attempts;
            public int Calls => Volatile.Read(ref _calls);

            public Task Invoke()
            {
                var index = Interlocked.Increment(ref _calls) - 1;
                return index < _attempts.Length
                    ? _attempts[index]()
                    : Task.FromException(new InvalidOperationException("Unexpected extra initializer call."));
            }
        }
    }
}
