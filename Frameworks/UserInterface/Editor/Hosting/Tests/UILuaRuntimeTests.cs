using System;
using System.IO;
using NUnit.Framework;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Com.Scheherazade.Common.UserInterface.Hosting.Tests
{
    public sealed class UILuaRuntimeTests
    {
        private const string Controller = "return function(api) return { version=1, activate=function(action) return action == 'allowed' end, back=function() return false end, dispose=function() end } end";

        [TearDown]
        public void TearDown() => Assert.That(UILuaRuntime.LiveEnvironmentCount, Is.Zero);

        [Test]
        public void EventOnlyControllerDisposesIdempotentlyAndStaleActionsAreInert()
        {
            var runtime = new UILuaRuntime(Controller, null, "@test");
            Assert.That(runtime.Activate("allowed"), Is.True);
            Assert.That(runtime.Activate("other"), Is.False);
            Assert.That(runtime.HandleBack(), Is.False);
            Assert.DoesNotThrow(runtime.Tick, "Existing event-only controllers need no tick function.");
            runtime.Dispose();
            runtime.Dispose();
            Assert.That(runtime.Activate("allowed"), Is.False);
            Assert.DoesNotThrow(runtime.Tick, "Disposed controllers never tick.");
        }

        [Test]
        public void DispatchPreservesRawValuesAndIsInertAfterTeardown()
        {
            const string source = @"return function()
                local c={version=1,activate=function() return false end,back=function() return false end,dispose=function() end}
                function c.event(kind,target,value,detail)
                    c.last=kind..':'..target..':'..detail
                    c.accepted=(value==0.1375) and 1 or 0
                end
                return c end";
            using (var runtime = new UILuaRuntime(source, null, "@events"))
            {
                runtime.DispatchEvent("change","arbitrary-field",0.1375,"pointer");
                Assert.That(runtime.GetString("last"), Is.EqualTo("change:arbitrary-field:pointer"));
                Assert.That(runtime.GetInteger("accepted"), Is.EqualTo(1));
                runtime.Dispose();
                Assert.DoesNotThrow(() => runtime.DispatchEvent("change","arbitrary-field"));
            }
        }

        [Test]
        public void OptionalTickRunsExactlyOncePerHostTickAndStopsOnDispose()
        {
            string source = "return function(api) local c={version=1,ticks=0}; c.activate=function() return false end; c.back=function() return false end; c.dispose=function() end; c.tick=function() c.ticks=c.ticks+1 end; return c end";
            var runtime = new UILuaRuntime(source, null, "@tick");
            try
            {
                Assert.That(runtime.GetInteger("ticks"), Is.Zero);
                runtime.Tick();
                runtime.Tick();
                Assert.That(runtime.GetInteger("ticks"), Is.EqualTo(2));
                runtime.Activate("ignored");
                Assert.That(runtime.GetInteger("ticks"), Is.EqualTo(2));
            }
            finally { runtime.Dispose(); }
            Assert.DoesNotThrow(runtime.Tick);
        }

        [Test]
        public void TickFailurePropagatesForExistingHostFailureHandlingAndDisposesCleanly()
        {
            string source = Controller.Replace("dispose=function() end", "dispose=function() end,tick=function() error('tick failure') end");
            using (var runtime = new UILuaRuntime(source, null, "@tick-failure"))
                Assert.Catch(runtime.Tick);
        }

        [TestCase("return function(")]
        [TestCase("return 42")]
        [TestCase("return")]
        [TestCase("return function(api) return { version=2 } end")]
        public void InvalidControllersReleaseNativeLuaState(string source)
        {
            Assert.Catch(() => new UILuaRuntime(source, null, "@invalid"));
        }

        [Test]
        public void RequiredModulesArePackageLocalAndDoNotLeakBetweenEnvironments()
        {
            var first = new TextAsset("return { allowed=true }");
            var second = new TextAsset("return { allowed=false }");
            string source = "local rules=require('rules'); return function(api) return { version=1, activate=function() return rules.allowed end, back=function() return false end, dispose=function() end } end";
            try
            {
                using (var a = new UILuaRuntime(source, null, "@a", new[] { new UILuaModule { moduleName = "rules", source = first } }))
                using (var b = new UILuaRuntime(source, null, "@b", new[] { new UILuaModule { moduleName = "rules", source = second } }))
                {
                    Assert.That(a.Activate("action"), Is.True);
                    Assert.That(b.Activate("action"), Is.False);
                }
            }
            finally { Object.DestroyImmediate(first); Object.DestroyImmediate(second); }
        }

        [Test]
        public void MissingModulesCannotFallThroughToLooseControllerFiles()
        {
            Assert.Catch(() => new UILuaRuntime("require('UI.Lua.HomeController'); " + Controller, null, "@missing", Array.Empty<UILuaModule>()));
        }

        [Test]
        public void OversizedControllerFailsBeforeCreatingLuaEnvironment()
        {
            Assert.Throws<InvalidDataException>(() => new UILuaRuntime(new string('x', UIPluginDefinition.MaximumSourceBytes + 1), null, "@oversized"));
        }

        [TestCase("Lua 5.3", false, false, false, true)]
        [TestCase("Lua 5.4", false, false, false, true)]
        [TestCase("Lua 5.1", false, false, false, false)]
        [TestCase("LuaJIT 2.1", false, false, false, false)]
        [TestCase("Lua 5.4", true, false, false, false)]
        [TestCase("Lua 5.4", false, true, false, false)]
        [TestCase("Lua 5.4", false, false, true, false)]
        public void InterpreterOnlyPolicyRemainsFailClosed(string version, bool global, bool loaded, bool preloaded, bool valid)
        {
            if (valid) Assert.DoesNotThrow(() => UILuaRuntime.ValidateInterpreter(version, global, loaded, preloaded));
            else Assert.Throws<NotSupportedException>(() => UILuaRuntime.ValidateInterpreter(version, global, loaded, preloaded));
        }
    }
}
