using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class CoroutineTests : TestHelper
	{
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
		public void ResumeExpandsHostArrayResults()
		{
			using var co = LuaThread.create(new Func<object[]>(() => new object[] { 1, 2 }));
			TestResult(co.resume(Array.Empty<object>()), true, 1, 2);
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
