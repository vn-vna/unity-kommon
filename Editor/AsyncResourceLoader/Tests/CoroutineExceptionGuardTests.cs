using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace Com.Scheherazade.Common.AsyncResourceLoader.Editor.Tests
{
    public sealed class CoroutineExceptionGuardTests
    {
        [Test]
        public void DisposingGuardDisposesNestedOperationsInOwnershipOrder()
        {
            var disposed = new List<string>();
            Exception error = null;
            IEnumerator guard = Guard(Outer(disposed), exception => error = exception);
            Assert.That(guard.MoveNext(), Is.True);
            ((IDisposable)guard).Dispose();
            Assert.That(disposed, Is.EqualTo(new[] { "inner", "outer" }));
            Assert.That(error, Is.Null);
        }

        [Test]
        public void NestedExecutionFailureStillDisposesAllOwnersAndReportsOnce()
        {
            var disposed = new List<string>();
            var errors = new List<Exception>();
            IEnumerator guard = Guard(Outer(disposed, true), errors.Add);
            Assert.That(guard.MoveNext(), Is.False);
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(errors[0].Message, Is.EqualTo("execution failed"));
            Assert.That(disposed, Is.EqualTo(new[] { "inner", "outer" }));
        }

        [Test]
        public void DisposalFailureIsReportedAndDoesNotPreventOtherCleanup()
        {
            var disposed = new List<string>();
            var errors = new List<Exception>();
            IEnumerator guard = Guard(Outer(disposed, false, true), errors.Add);
            Assert.That(guard.MoveNext(), Is.True);
            ((IDisposable)guard).Dispose();
            Assert.That(errors.Count, Is.EqualTo(1));
            Assert.That(errors[0].Message, Is.EqualTo("cleanup failed"));
            Assert.That(disposed, Is.EqualTo(new[] { "inner", "outer" }));
        }

        [Test]
        public void ExecutionAndDisposalFailuresAreBothPreserved()
        {
            var disposed = new List<string>();
            Exception error = null;
            IEnumerator guard = Guard(Outer(disposed, true, true), exception => error = exception);
            Assert.That(guard.MoveNext(), Is.False);
            Assert.That(error, Is.TypeOf<AggregateException>());
            Assert.That(((AggregateException)error).InnerExceptions.Count, Is.EqualTo(2));
            Assert.That(disposed, Is.EqualTo(new[] { "inner", "outer" }));
        }

        private static IEnumerator Outer(List<string> disposed, bool fail = false, bool failCleanup = false)
        {
            try { yield return Inner(disposed, fail); }
            finally
            {
                disposed.Add("outer");
                if (failCleanup) throw new InvalidOperationException("cleanup failed");
            }
        }

        private static IEnumerator Inner(List<string> disposed, bool fail)
        {
            try
            {
                if (fail) throw new InvalidOperationException("execution failed");
                yield return null;
            }
            finally
            {
                disposed.Add("inner");
            }
        }

        private static IEnumerator Guard(IEnumerator operation, Action<Exception> error)
        {
            Type type = typeof(ResourceLoadingHandler<TextAsset>).Assembly.GetType(
                "Com.Scheherazade.Common.AsyncResourceLoader.CoroutineExceptionGuard", true);
            return (IEnumerator)type.GetMethod("Run", BindingFlags.Static | BindingFlags.Public)
                .Invoke(null, new object[] { operation, error });
        }
    }
}
