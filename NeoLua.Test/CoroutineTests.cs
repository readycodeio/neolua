using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class CoroutineTests : TestHelper
	{
		[TestMethod]
		public void InvalidEndResumeCannotReleaseOutstandingResume()
		{
			using var co = LuaThread.create(new Func<string>(() => "done"));
			var pending = co.BeginResume(Array.Empty<object>());
			Assert.ThrowsExactly<LuaRuntimeException>(() => co.EndResume(null));
			Assert.ThrowsExactly<InvalidOperationException>(() => co.BeginResume(Array.Empty<object>()));
			TestResult(co.EndResume(pending), true, "done");
		}

		[TestMethod]
		public async Task WrapRejectsRunningAndNormalCoroutinesWithoutWaiting()
		{
			await Task.Run(() => TestCode("""
				local f
				f = coroutine.wrap(function()
					local running, first = pcall(f)
					local inner = coroutine.wrap(function() return pcall(f) end)
					return running, first, inner()
				end)
				return f()
				""", false, "cannot resume non-suspended coroutine", false, "cannot resume non-suspended coroutine"))
				.WaitAsync(TimeSpan.FromSeconds(5));
		}

		[TestMethod]
		public async Task ResumeRejectsRunningCoroutineWithoutWaiting()
		{
			await Task.Run(() => TestCode("""
				local co = coroutine.create(function()
					local running = coroutine.running()
					return coroutine.resume(running)
				end)
				return coroutine.resume(co)
				""", true, false, "cannot resume non-suspended coroutine"))
				.WaitAsync(TimeSpan.FromSeconds(5));
		}

		[TestMethod]
		public void WrapForwardsWideInitialArgumentLists()
			=> TestCode("""
				local f = coroutine.wrap(function(...) return select('#', ...), select(15, ...) end)
				return f(1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,nil)
				""", 16, 15, null);

		[TestMethod]
		public void WrapFromClrRetainsResumeStatus()
		{
			var wrapped = LuaThread.wrap(new Func<string>(() => "done"));
			TestResult(wrapped(Array.Empty<object>()), true, "done");
			TestResult(wrapped(Array.Empty<object>()), false, "cannot resume dead coroutine");
		}

		[TestMethod]
		public void WrapForwardsSingleNilToLibraryFunction()
			=> TestCode("local co = coroutine.wrap(table.pack) return co(nil).n", 1);

		[TestMethod]
		public void WrapRejectsInvalidTargetAtCreation()
			=> TestCode("""
				local missing = pcall(coroutine.wrap)
				local invalid = pcall(coroutine.wrap, nil)
				local callable = pcall(coroutine.wrap, setmetatable({}, {__call = function() end}))
				return missing, invalid, callable
				""", false, false, false);

		[TestMethod]
		public void WrapReturnsNextMatchWithoutStatus()
			=> TestCode("""
				local f = string.gmatch('1 2 3 4 5', '%d+')
				assert(f() == '1')
				local co = coroutine.wrap(f)
				return co()
				""", "2");

		[TestMethod]
		public void WrapForwardsArgumentsAndResultsAcrossYield()
			=> TestCode("""
				local co = coroutine.wrap(function(...)
					return coroutine.yield(...)
				end)
				local first = table.pack(co(nil, 'start', nil))
				return first.n, first[1], first[2], first[3], co(false, 'end', nil)
				""", 3, null, "start", null, false, "end", null);

		[TestMethod]
		public void WrapPreservesEmptyReturnAndRaisesOnDeadCoroutine()
			=> TestCode("""
				local co = coroutine.wrap(function() return end)
				local count = select('#', co())
				return count, pcall(co)
				""", 0, false, "cannot resume dead coroutine");

		[TestMethod]
		public void WrapRaisesOriginalTableAfterYieldAndPreservesNilErrors()
			=> TestCode("""
				local reason = {}
				local co = coroutine.wrap(function()
					coroutine.yield()
					error(reason, 0)
				end)
				local count = select('#', co())
				local ok, problem = pcall(co)
				return count, ok, rawequal(reason, problem), pcall(coroutine.wrap(function() error(nil, 0) end))
				""", 0, false, true, false, null);

		[TestMethod]
		public void WrapDistinguishesHostFailuresFromExplicitExceptionValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var reason = new InvalidOperationException("host error");
			env["reason"] = reason;
			env["fail"] = new Action(() => throw reason);
			TestResult(env.DoChunk("""
				local ok, message = pcall(coroutine.wrap(fail))
				return ok, message, pcall(coroutine.wrap(function() error(reason, 0) end))
				""", "test.lua"), false, "host error", false, reason);
		}

		[TestMethod]
		public void ReturningWithoutYieldFinishesOnceAndPreservesNilResults()
		{
			TestCode("""
				local calls = 0
				local co = coroutine.create(function()
					calls = calls + 1
					return "first", nil, "third", nil
				end)
				local function check(...)
					local status = coroutine.status(co)
					local again = coroutine.resume(co)
					local last = coroutine.resume(co)
					return status, again, last, calls, ...
				end
				return check(coroutine.resume(co))
				""", "dead", false, false, 1, true, "first", null, "third", null);
		}

		[TestMethod]
		public void EmptyReturnHasOnlySuccessFlag()
		{
			TestCode("""
				local co = coroutine.create(function() return end)
				return coroutine.resume(co)
				""", true);
		}

		[TestMethod]
		public void RepeatedYieldsFinishOnReturnWithoutAnExtraResume()
		{
			TestCode("""
				local co = coroutine.create(function(value)
					for i = 1, 200 do
						value = coroutine.yield(value + 1)
					end
					return value, "done"
				end)
				for i = 1, 200 do
					local ok, value = coroutine.resume(co, i)
					assert(ok and value == i + 1 and coroutine.status(co) == "suspended")
				end
				local ok, value, message = coroutine.resume(co, "final")
				local status = coroutine.status(co)
				local again = coroutine.resume(co)
				return ok, value, message, status, again
				""", true, "final", "done", "dead", false);
		}

		[TestMethod]
		public void BeginEndResumeSignalsTerminalReturnAndRejectsLaterCalls()
		{
			using var co = LuaThread.create(new Func<string>(() => "done"));
			var result = co.BeginResume(Array.Empty<object>());
			Assert.IsTrue(result.AsyncWaitHandle.WaitOne(TimeSpan.FromSeconds(5)));
			Assert.AreEqual(LuaThreadStatus.Dead, co.Status);
			TestResult(co.EndResume(result), true, "done");
			var again = co.BeginResume(Array.Empty<object>());
			Assert.IsTrue(again.IsCompleted);
			TestResult(co.EndResume(again), false, "cannot resume dead coroutine");
		}

		[TestMethod]
		public void ResumeReturnsOriginalError()
		{
			TestCode("""
				local co = coroutine.create(function() error("stopped", 0) end)
				return coroutine.resume(co)
				""", false, "stopped");
		}

		[TestMethod]
		public void FailedCoroutineCannotRestart()
		{
			TestCode("""
				local calls = 0
				local co = coroutine.create(function()
					calls = calls + 1
					error("stopped", 0)
				end)
				coroutine.resume(co)
				local status = coroutine.status(co)
				local ok, message = coroutine.resume(co)
				local again = coroutine.resume(co)
				return status, ok, message, again, calls
				""", "dead", false, "cannot resume dead coroutine", false, 1);
		}

		[TestMethod]
		public void ResumePreservesErrorObjectAfterYield()
		{
			TestCode("""
				local reason = {}
				local co = coroutine.create(function()
					coroutine.yield("ready")
					error(reason, 0)
				end)
				local started, first = coroutine.resume(co)
				local ok, problem = coroutine.resume(co)
				return started, first, ok, rawequal(reason, problem), coroutine.status(co)
				""", true, "ready", false, true, "dead");
		}

		[TestMethod]
		public void ResumeDoesNotStringifyTableErrors()
		{
			TestCode("""
				local calls = 0
				local reason = setmetatable({}, { __tostring = function()
					calls = calls + 1
					error("whoops", 0)
				end })
				local co = coroutine.create(function() error(reason, 0) end)
				local ok, problem = coroutine.resume(co)
				return ok, rawequal(reason, problem), type(problem), calls
				""", false, true, "table", 0);
		}

		[TestMethod]
		public void ResumePreservesHostArraysAndExpandsLuaResults()
		{
			object[] items = { 1, 2 };
			using var array = LuaThread.create(new Func<object[]>(() => items));
			var result = array.resume(Array.Empty<object>());
			TestResult(result, true, items);
			Assert.AreSame(items, result[1]);

			using var multiple = LuaThread.create(new Func<LuaResult>(() => new LuaResult(items)));
			TestResult(multiple.resume(Array.Empty<object>()), true, 1, 2);
		}

		[TestMethod]
		public void ThrowingTableFormatterCannotBreakClrDiagnostics()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment<LuaGlobal>();
			var reason = env.DoChunk("""
				calls = 0
				return setmetatable({}, { __tostring = function()
					calls = calls + 1
					error("whoops", 0)
				end })
				""", "test.lua")[0];
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => LuaGlobal.LuaError(reason, 0));
			Assert.AreEqual(0, env["calls"]);
			Assert.AreEqual("table", error.Message);
			Assert.AreEqual("table", error.Message);
			Assert.AreEqual(1, env["calls"]);
		}

		[TestMethod]
		public void ClrDiagnosticFormatsTableOnFirstMessageReadOnly()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment<LuaGlobal>();
			var reason = env.DoChunk("""
				calls = 0
				return setmetatable({}, { __tostring = function()
					calls = calls + 1
					return "diagnostic"
				end })
				""", "test.lua")[0];
			var error = Assert.ThrowsExactly<LuaRuntimeException>(() => LuaGlobal.LuaError(reason, 0));
			Assert.AreEqual(0, env["calls"]);
			Assert.AreEqual("diagnostic", error.Message);
			Assert.AreEqual(1, env["calls"]);
			Assert.AreEqual("diagnostic", error.Message);
			Assert.AreEqual(1, env["calls"]);
		}

		[TestMethod]
		public void ResumeReturnsHostExceptionWithoutInvocationWrapper()
		{
			var problem = new InvalidOperationException("stopped");
			using var co = LuaThread.create(new Action(() => throw problem));
			TestResult(co.resume(Array.Empty<object>()), false, problem);
			Assert.AreEqual(LuaThreadStatus.Dead, co.Status);
		}

		[TestMethod]
		public void ResumePreservesNilError()
		{
			TestCode("""
				local co = coroutine.create(function() error(nil, 0) end)
				return coroutine.resume(co)
				""", false, null);
		}
	}
}
