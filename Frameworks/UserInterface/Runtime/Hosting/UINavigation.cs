using System;
using System.Collections.Generic;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    public interface IUINavigationPresenter
    {
        void ShowScreen(string screen);
        void OpenModal(string modal, string invoker, string previous);
        void CloseModal(string modal, string invoker, string previous, bool restoreFocus);
    }

    /// <summary>The sole screen/modal authority; presenters apply validated candidates.</summary>
    public sealed class UINavigation
    {
        public const int MaximumModalDepth = 8;
        private readonly HashSet<string> _screens;
        private readonly HashSet<string> _modals;
        private readonly List<ModalFrame> _stack = new List<ModalFrame>(MaximumModalDepth);
        private IUINavigationPresenter _presenter;
        private bool _changing;

        public string Screen { get; private set; }
        public int ModalCount => _stack.Count;
        public string ActiveModal => _stack.Count == 0 ? null : _stack[_stack.Count - 1].Id;

        public UINavigation(IEnumerable<string> screens, IEnumerable<string> modals, string initialScreen)
        {
            _screens = new HashSet<string>(screens ?? throw new ArgumentNullException(nameof(screens)), StringComparer.Ordinal);
            _modals = new HashSet<string>(modals ?? throw new ArgumentNullException(nameof(modals)), StringComparer.Ordinal);
            if (!_screens.Contains(initialScreen)) throw new ArgumentException("Initial screen is not registered.", nameof(initialScreen));
            Screen = initialScreen;
        }

        public void Attach(IUINavigationPresenter presenter)
        {
            if (presenter == null) throw new ArgumentNullException(nameof(presenter));
            if (_presenter != null) throw new InvalidOperationException("UI navigation already has a presenter.");
            if (_stack.Count != 0) throw new InvalidOperationException("Clear modal state before attaching a new presenter.");
            presenter.ShowScreen(Screen);
            _presenter = presenter;
        }

        public void Detach(IUINavigationPresenter presenter)
        {
            if (!ReferenceEquals(_presenter, presenter)) return;
            try { CloseAll(); }
            finally
            {
                _stack.Clear();
                _presenter = null;
            }
        }

        public bool ShowScreen(string screen)
        {
            EnsurePresenter();
            if (!_screens.Contains(screen) || _stack.Count != 0) return false;
            if (Screen == screen) return true;
            Change(() => _presenter.ShowScreen(screen));
            Screen = screen;
            return true;
        }

        public bool OpenModal(string modal, string invoker)
        {
            EnsurePresenter();
            if (!_modals.Contains(modal) || _stack.Count >= MaximumModalDepth || string.IsNullOrEmpty(invoker)) return false;
            foreach (ModalFrame frame in _stack)
                if (frame.Id == modal) return false;
            Change(() => _presenter.OpenModal(modal, invoker, ActiveModal));
            _stack.Add(new ModalFrame(modal, invoker));
            return true;
        }

        public bool CloseModal(bool restoreFocus = true)
        {
            EnsurePresenter();
            if (_stack.Count == 0) return false;
            ModalFrame top = _stack[_stack.Count - 1];
            string previous = _stack.Count > 1 ? _stack[_stack.Count - 2].Id : null;
            Change(() => _presenter.CloseModal(top.Id, top.Invoker, previous, restoreFocus));
            _stack.RemoveAt(_stack.Count - 1);
            return true;
        }

        public void CloseAll()
        {
            while (_stack.Count != 0) CloseModal(false);
        }

        private void EnsurePresenter()
        {
            if (_presenter == null) throw new InvalidOperationException("UI navigation has no mounted presenter.");
            if (_changing) throw new InvalidOperationException("A UI navigation presentation cannot reenter navigation.");
        }

        private void Change(Action apply)
        {
            _changing = true;
            try { apply(); }
            finally { _changing = false; }
        }

        private readonly struct ModalFrame
        {
            public readonly string Id;
            public readonly string Invoker;
            public ModalFrame(string id, string invoker) { Id = id; Invoker = invoker; }
        }
    }
}
