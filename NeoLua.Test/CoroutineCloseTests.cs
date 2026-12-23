using System;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class CoroutineCloseTests : TestHelper
	{
		[TestMethod]
		public void LuaCloseLeavesTheCompletedAsyncResultUsableUntilDispose()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			using var thread = LuaThread.create(new Action(() => LuaThread.yield(Array.Empty<object>())));
			env["co"] = thread;
			var result = thread.BeginResume(Array.Empty<object>());
			var handle = result.AsyncWaitHandle;
			TestResult(thread.EndResume(result), true);
			TestResult(env.DoChunk("return coroutine.close(co)", "close.lua"), true);
			Assert.AreEqual(LuaThreadStatus.Dead, thread.Status);
			Assert.IsTrue(result.IsCompleted);
			Assert.AreSame(handle, result.AsyncWaitHandle);
			Assert.IsTrue(handle.WaitOne(0));
			thread.Dispose();
			Assert.IsTrue(result.IsCompleted);
			Assert.ThrowsExactly<ObjectDisposedException>(() => _ = result.AsyncWaitHandle);
		}

		[TestMethod]
		public async Task FaultedHostChildCannotPreventCoroutineCleanup()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			Task child = null;
			env["spawn"] = new Action(() => child = Task.Factory.StartNew(
				() => throw new InvalidOperationException("child failure"), TaskCreationOptions.AttachedToParent));
			var result = env.DoChunk("""
				local cleaned = false
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function() cleaned = true end})
					spawn()
					coroutine.yield()
				end)
				assert(coroutine.resume(co))
				local ok, done = pcall(coroutine.close, co)
				return ok, done, cleaned, coroutine.status(co)
				""", "close.lua");
			await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => child);
			TestResult(result, true, true, true, "dead");
		}

		[TestMethod]
		public void CloseReportsHostCleanupErrorsAsLuaMessages()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["fail"] = new Action<object, object>((_, _) => throw new InvalidOperationException("close failed"));
			TestResult(env.DoChunk("""
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = fail})
					coroutine.yield()
				end)
				assert(coroutine.resume(co))
				return coroutine.close(co)
				""", "close.lua"), false, "close failed");
		}

		[TestMethod]
		public void ClosingBeforeStartNeverRunsTheBody()
			=> TestCode("""
				local ran = false
				local co = coroutine.create(function() ran = true end)
				local done = table.pack(coroutine.close(co))
				local again = coroutine.close(co)
				return done.n, done[1], again, ran, coroutine.status(co), coroutine.resume(co)
				""", 1, true, true, false, "dead", false, "cannot resume dead coroutine");

		[TestMethod]
		public void ClosingAfterNormalReturnDoesNotRepeatCleanup()
			=> TestCode("""
				local calls = 0
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function() calls = calls + 1 end})
					return 42
				end)
				local ok, value = coroutine.resume(co)
				local before = calls
				local closed = coroutine.close(co)
				return ok, value, before, calls, closed, coroutine.close(co)
				""", true, 42, 1, 1, true, true);

		[TestMethod]
		public void CloseUnwindsThroughProtectedCallsWithoutRunningHandlersOrContinuations()
			=> TestCode("""
				local trace = ''
				local co
				local function resource(name)
					return setmetatable({}, {__close = function(_, reason)
						assert(reason == nil and co == coroutine.running() and coroutine.status(co) == 'running')
						local ok, message = pcall(coroutine.close, co)
						assert(not ok and message == 'cannot close a running coroutine')
						trace = trace .. name
					end})
				end
				co = coroutine.create(function()
					local a <close> = resource('A')
					pcall(function()
						xpcall(function()
							local b <close> = resource('B')
							coroutine.yield('ready')
							trace = trace .. 'continued'
						end, function() trace = trace .. 'handler' end)
						trace = trace .. 'xpcall'
					end)
					trace = trace .. 'pcall'
				end)
				local ok, value = coroutine.resume(co)
				local before = trace
				local done, reason = coroutine.close(co)
				local again = coroutine.close(co)
				return ok, value, before, done, reason, again, trace, coroutine.status(co), coroutine.resume(co)
				""", true, "ready", "", true, null, true, "BA", "dead", false, "cannot resume dead coroutine");

		[TestMethod]
		public void LegacyCatchCannotInterceptCloseButStillCatchesErrors()
			=> TestCode("""
				local trace = ''
				local co = coroutine.create(function()
					do
						local a <close> = setmetatable({}, {__close = function(_, e) trace = trace .. e end})
						error('caught', 0)
					end(function(e) trace = trace .. '!' end)
					do coroutine.yield() end(function(e) trace = trace .. 'handler' end)
					trace = trace .. 'continued'
				end)
				local ok = coroutine.resume(co)
				local done = coroutine.close(co)
				return ok, done, trace
				""", true, true, "caught!");

		[TestMethod]
		public void LegacyRethrowDoesNotProtectTheOuterScope()
			=> TestCode("""
				local trace = ''
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function(_, e) trace = trace .. e end})
					do error('body', 0) end(function(e) rethrow end)
				end)
				local ok, err = coroutine.resume(co)
				local before = trace
				local closed, reason = coroutine.close(co)
				return ok, err, before, closed, reason, trace
				""", false, "body", "", false, "body", "body");

		[TestMethod]
		public void LegacyFinallyFailureReplacesCloseAndCannotBeResumed()
			=> TestCode("""
				local seen
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function(_, e) seen = e end})
					do coroutine.yield() end(function error('finally', 0) end)
				end)
				assert(coroutine.resume(co))
				local closed, reason = coroutine.close(co)
				return closed, reason, seen, coroutine.resume(co)
				""", false, "finally", "finally", false, "cannot resume dead coroutine");

		[TestMethod]
		public void FailedCoroutineDefersOnlyUnprotectedCleanupAndPreservesError()
			=> TestCode("""
				local trace = ''
				local reason = {}
				local co
				co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function(_, e)
						assert(e == reason and coroutine.running() == co)
						trace = trace .. 'A'
					end})
					local ok, msg = xpcall(function()
						local b <close> = setmetatable({}, {__close = function(_, e) trace = trace .. e end})
						error('inner', 0)
					end, function(e) return e .. '!' end)
					assert(not ok and msg == trace)
					error(reason, 0)
				end)
				local ok, err = coroutine.resume(co)
				local before = trace
				local status = coroutine.status(co)
				local again = coroutine.resume(co)
				local done, why = coroutine.close(co)
				return ok, err == reason, before, status, again, done, why == reason, trace, coroutine.close(co)
				""", false, true, "inner!", "dead", false, false, true, "inner!A", true);

		[TestMethod]
		public void CloseReturnsOriginalNilFailureExactlyOnce()
			=> TestCode("""
				local co = coroutine.create(function() error(nil, 0) end)
				coroutine.resume(co)
				local result = table.pack(coroutine.close(co))
				return result.n, result[1], result[2], coroutine.close(co)
				""", 2, false, null, true);

		[TestMethod]
		public void ClosePropagatesReplacementErrorsAndRunsRemainingClosers()
			=> TestCode("""
				local first, last = {}, {}
				local trace = ''
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function(_, e)
						assert(e == first)
						trace = trace .. 'A'
						error(last, 0)
					end})
					local b <close> = setmetatable({}, {__close = function(_, e)
						assert(e == nil)
						trace = trace .. 'B'
						error(first, 0)
					end})
					coroutine.yield()
				end)
				assert(coroutine.resume(co))
				local done, why = coroutine.close(co)
				return done, why == last, trace, coroutine.close(co)
				""", false, true, "BA", true);

		[TestMethod]
		public void CloseForbidsYieldButAllowsProtectedCallsInClosers()
			=> TestCode("""
				local caught
				local co = coroutine.create(function()
					local a <close> = setmetatable({}, {__close = function()
						local ok, msg = pcall(error, 'inner', 0)
						caught = not ok and msg
						coroutine.yield()
					end})
					coroutine.yield()
				end)
				assert(coroutine.resume(co))
				local ok, err = coroutine.close(co)
				return caught, ok, err, coroutine.status(co), coroutine.close(co)
				""", "inner", false, "attempt to yield across a C-call boundary", "dead", true);

		[TestMethod]
		public void WrapClosesBeforeRethrowAndConsumesTheFailure()
			=> TestCode("""
				local body, cleanup = {}, {}
				local seen, co
				local f = coroutine.wrap(function()
					co = coroutine.running()
					local a <close> = setmetatable({}, {__close = function(_, e)
						seen = e
						error(cleanup, 0)
					end})
					error(body, 0)
				end)
				local ok, why = pcall(f)
				return ok, why == cleanup, seen == body, coroutine.close(co)
				""", false, true, true, true);

		[TestMethod]
		public void CloseRejectsRunningAndNormalThreadsAndInvalidArguments()
			=> TestCode("""
				local main = coroutine.running()
				local ok, msg = pcall(coroutine.close, main)
				local missing = pcall(coroutine.close)
				local invalid = pcall(coroutine.close, {})
				local co = coroutine.create(function()
					return pcall(coroutine.close, main)
				end)
				return ok, msg, missing, invalid, coroutine.resume(co)
				""", false, "cannot close a running coroutine", false, false, true, false, "cannot close a normal coroutine");
	}
}
