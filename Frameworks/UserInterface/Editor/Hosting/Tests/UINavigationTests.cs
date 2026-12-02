using System;
using System.Linq;
using NUnit.Framework;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Tests
{
    public sealed class UINavigationTests
    {
        [Test]
        public void NativeNavigationOwnsModalOrderAndInvokerRestoration()
        {
            var navigation = new UINavigation(new[] { "home", "shop" }, new[] { "settings", "language" }, "home");
            var presenter = new Presenter();
            navigation.Attach(presenter);
            Assert.That(navigation.OpenModal("settings", "settings-button"), Is.True);
            Assert.That(navigation.OpenModal("language", "language-button"), Is.True);
            Assert.That(navigation.ModalCount, Is.EqualTo(2));
            Assert.That(navigation.ActiveModal, Is.EqualTo("language"));
            Assert.That(navigation.ShowScreen("shop"), Is.False);
            Assert.That(navigation.CloseModal(), Is.True);
            Assert.That(presenter.Previous, Is.EqualTo("settings"));
            Assert.That(presenter.Invoker, Is.EqualTo("language-button"));
            Assert.That(presenter.RestoreFocus, Is.True);
            navigation.CloseAll();
            Assert.That(navigation.ModalCount, Is.Zero);
            Assert.That(navigation.ShowScreen("shop"), Is.True);
            Assert.That(navigation.Screen, Is.EqualTo("shop"));
        }

        [Test]
        public void InvalidAndDuplicateNavigationDoesNotPublishCandidates()
        {
            var navigation = new UINavigation(new[] { "home" }, new[] { "settings" }, "home");
            var presenter = new Presenter();
            navigation.Attach(presenter);
            Assert.That(navigation.ShowScreen("unknown"), Is.False);
            Assert.That(navigation.OpenModal("unknown", "button"), Is.False);
            Assert.That(navigation.OpenModal("settings", null), Is.False);
            Assert.That(navigation.OpenModal("settings", "button"), Is.True);
            Assert.That(navigation.OpenModal("settings", "button"), Is.False);
            Assert.That(navigation.ModalCount, Is.EqualTo(1));
        }

        [Test]
        public void FailedPresentationLeavesNavigationStateUncommitted()
        {
            var navigation = new UINavigation(new[] { "home" }, new[] { "settings" }, "home");
            var presenter = new Presenter { ThrowOnOpen = true };
            navigation.Attach(presenter);
            Assert.Throws<InvalidOperationException>(() => navigation.OpenModal("settings", "button"));
            Assert.That(navigation.ModalCount, Is.Zero);
            presenter.ThrowOnOpen = false;
            Assert.That(navigation.OpenModal("settings", "button"), Is.True);
        }

        [Test]
        public void ModalDepthIsBoundedAndDetachClearsOnlyItsOwnPresenter()
        {
            string[] ids = Enumerable.Range(0, 9).Select(index => "modal-" + index).ToArray();
            var navigation = new UINavigation(new[] { "home" }, ids, "home");
            var presenter = new Presenter();
            navigation.Attach(presenter);
            foreach (string id in ids.Take(8)) Assert.That(navigation.OpenModal(id, "button"), Is.True);
            Assert.That(navigation.OpenModal(ids[8], "button"), Is.False);
            navigation.Detach(new Presenter());
            Assert.That(navigation.ModalCount, Is.EqualTo(8));
            navigation.Detach(presenter);
            Assert.That(navigation.ModalCount, Is.Zero);
            Assert.Throws<InvalidOperationException>(() => navigation.ShowScreen("home"));
            navigation.Attach(new Presenter());
            navigation.Detach(presenter);
            Assert.That(navigation.ShowScreen("home"), Is.True);
        }

        private sealed class Presenter : IUINavigationPresenter
        {
            public string Previous;
            public string Invoker;
            public bool RestoreFocus;
            public bool ThrowOnOpen;
            public void ShowScreen(string screen) { }
            public void OpenModal(string modal, string invoker, string previous)
            {
                if (ThrowOnOpen) throw new InvalidOperationException("presentation failure");
                Previous = previous;
            }
            public void CloseModal(string modal, string invoker, string previous, bool restoreFocus)
            {
                Invoker = invoker;
                Previous = previous;
                RestoreFocus = restoreFocus;
            }
        }
    }
}
