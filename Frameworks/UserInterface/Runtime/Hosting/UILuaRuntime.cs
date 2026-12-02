#if UNITY_EDITOR || !CREATIVE_SIMULATOR_BUILD
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using XLua;

namespace Com.Scheherazade.Common.UserInterface.Hosting
{
    /// <summary>One first-party plugin controller. No delegates or Lua handles escape its owner.</summary>
    public sealed class UILuaRuntime : IDisposable
    {
        private LuaEnv _environment;
        private LuaTable _controller;
        private LuaFunction _activate;
        private LuaFunction _back;
        private LuaFunction _dispose;
        private LuaFunction _tick;
        private LuaFunction _event;

        public static int LiveEnvironmentCount { get; private set; }

        public UILuaRuntime(string source, object api, string chunkName, IReadOnlyList<UILuaModule> modules = null)
        {
            ValidateSource(source);
            try
            {
                _environment = new LuaEnv();
                LiveEnvironmentCount++;
                VerifyInterpreter(_environment);
                if (modules != null)
                {
                    var sources = new Dictionary<string, byte[]>(StringComparer.Ordinal);
                    foreach (UILuaModule module in modules)
                        sources.Add(module.moduleName, Encoding.UTF8.GetBytes(module.source.text));
                    _environment.AddLoader((ref string name) =>
                    {
                        if (!sources.TryGetValue(name, out byte[] bytes))
                            throw new InvalidDataException("Lua module is outside the mounted UI plugin: " + name);
                        return bytes;
                    });
                    // Installed xLua registers its custom searcher at index 3.
                    // Do not fall through to loose Resources/filesystem/native libraries.
                    _environment.DoString("package.searchers = { package.searchers[3] }; package.path = ''; package.cpath = ''; package.loadlib = nil",
                        "@ui-package-module-policy");
                }
                using (LuaFunction factory = TakeHandle<LuaFunction>(_environment.DoString(source, chunkName),
                    "UI Lua controller must return one factory function."))
                    _controller = TakeHandle<LuaTable>(factory.Call(api), "UI Lua controller must return one controller table.");
                if (_controller.Get<int>("version") != 1) throw new InvalidDataException("UI Lua controller must return a version 1 controller table.");
                _activate = RequiredFunction("activate");
                _back = RequiredFunction("back");
                _dispose = RequiredFunction("dispose");
                _tick = _controller.Get<LuaFunction>("tick");
                _event = _controller.Get<LuaFunction>("event");
            }
            catch { Release(); throw; }
        }

        public bool Activate(string action) => _environment != null && ReadBoolean(_activate.Call(action));
        public bool HandleBack() => _environment != null && ReadBoolean(_back.Call());
        public void DispatchEvent(string kind, string target, double value = 0, string detail = null)
        {
            if (_event != null) ReleaseHandles(_event.Call(kind, target, value, detail));
        }
        public int GetInteger(string name) => _controller == null ? 0 : _controller.Get<int>(name);
        public string GetString(string name) => _controller == null ? null : _controller.Get<string>(name);
        public void Tick()
        {
            if (_environment == null) return;
            if (_tick != null) ReleaseHandles(_tick.Call());
            _environment.Tick();
        }

        public void Dispose()
        {
            if (_environment == null) return;
            try { if (_dispose != null) ReleaseHandles(_dispose.Call()); }
            finally { Release(); }
        }

        public static void ValidateInterpreter(string version, bool jitGlobal, bool jitLoaded, bool jitPreloaded)
        {
            if ((version != "Lua 5.3" && version != "Lua 5.4") || jitGlobal || jitLoaded || jitPreloaded)
                throw new NotSupportedException("UI plugins require standard Lua 5.3/5.4 without JIT. LuaJIT and jit.off() are not supported.");
        }

        public static void VerifyInterpreter(LuaEnv environment)
        {
            object[] identity = environment.DoString(
                "return _VERSION, jit ~= nil, package.loaded.jit ~= nil, package.preload.jit ~= nil", "@interpreter-only-policy"
            );
            if (identity == null || identity.Length != 4 || !(identity[0] is string version) ||
                !(identity[1] is bool global) || !(identity[2] is bool loaded) || !(identity[3] is bool preloaded))
                throw new NotSupportedException("Cannot verify the Lua runtime identity; UI scripts will not execute.");
            ValidateInterpreter(version, global, loaded, preloaded);
        }

        private static void ValidateSource(string source)
        {
            if (string.IsNullOrWhiteSpace(source)) throw new InvalidDataException("UI Lua controller source is empty.");
            if (Encoding.UTF8.GetByteCount(source) > UIPluginDefinition.MaximumSourceBytes)
                throw new InvalidDataException("UI Lua controller exceeds its 64 KiB source budget.");
        }

        private LuaFunction RequiredFunction(string name) => _controller.Get<LuaFunction>(name)
            ?? throw new InvalidDataException("UI Lua controller is missing function '" + name + "'.");

        private static bool ReadBoolean(object[] result)
        {
            if (result != null && result.Length == 1 && result[0] is bool value) return value;
            ReleaseHandles(result);
            throw new InvalidDataException("UI Lua actions must return one boolean.");
        }

        private static T TakeHandle<T>(object[] values, string message) where T : LuaBase
        {
            if (values != null && values.Length == 1 && values[0] is T handle) return handle;
            ReleaseHandles(values);
            throw new InvalidDataException(message);
        }

        private static void ReleaseHandles(object[] values)
        {
            if (values == null) return;
            foreach (object value in values)
                if (value is LuaBase handle) handle.Dispose();
        }

        private void Release()
        {
            _activate?.Dispose();
            _back?.Dispose();
            _dispose?.Dispose();
            _tick?.Dispose();
            _event?.Dispose();
            _controller?.Dispose();
            _activate = null;
            _back = null;
            _dispose = null;
            _tick = null;
            _event = null;
            _controller = null;
            LuaEnv environment = _environment;
            _environment = null;
            if (environment == null) return;
            try { environment.Dispose(true); }
            finally { LiveEnvironmentCount--; }
        }
    }
}
#endif
