using System;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ProtectedCallTests : TestHelper
	{
		[TestMethod]
		public void FailureHasExactlyTwoResultsEvenForNil()
			=> TestCode("return pcall(error, nil)", false, null);

		[TestMethod]
		public void PreservesFalseAndNeverFormatsTableErrors()
			=> TestCode("""
				local calls = 0
				local reason = setmetatable({}, { __tostring = function() calls = calls + 1 end })
				local ok, problem = pcall(error, reason)
				return ok, rawequal(reason, problem), calls, pcall(error, false)
				""", false, true, 0, false, false);

		[TestMethod]
		public void HandlerSeesOnlyErrorAndReturnsOneResult()
			=> TestCode("""
				local reason = {}
				local function handle(value, ...)
					return select("#", ...) == 0 and rawequal(reason, value), "extra"
				end
				return xpcall(error, handle, reason, 0)
				""", false, true);

		[TestMethod]
		public void NilErrorStillSuppliesOneArgumentAndEmptyHandlerResultIsNil()
			=> TestCode("""
				local count
				local ok, err = xpcall(error, function(...) count = select("#", ...) end, nil)
				return count, ok, err, xpcall(error, function() end)
				""", 1, false, null, false, null);

		[TestMethod]
		public void SuccessForwardsArgumentsAndPreservesTrailingNils()
			=> TestCode("""
				local function echo(...) return select("#", ...), ... end
				return xpcall(echo, error, nil, 2, nil)
				""", true, 3, null, 2, null);

		[TestMethod]
		public void MissingFunctionAndInvalidHandlersFailBeforeTargetRuns()
			=> TestCode("""
				local called = false
				local function f() called = true end
				local a = pcall(pcall)
				local b = pcall(xpcall, f)
				local c = pcall(xpcall, f, setmetatable({}, {__call = f}))
				return a, b, c, called, pcall(nil)
				""", false, false, false, false, false, "attempt to call a nil value");

		[TestMethod]
		public void HandlerCanRecoverFromItsOwnError()
			=> TestCode("""
				local function handler(e)
					if e == "first" then error("second", 0) end
					return e
				end
				return xpcall(error, handler, "first", 0)
				""", false, "second");

		[TestMethod]
		public void RepeatedHandlerErrorsAreBounded()
			=> TestCode("return xpcall(error, error, 'first')", false, "error in error handling");

		[TestMethod]
		public void HostFailuresBecomeMessagesButExplicitExceptionValuesKeepIdentity()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var reason = new TargetInvocationException("host error", new Exception("inner"));
			env["reason"] = reason;
			env["fail"] = new Action(() => throw reason);
			TestResult(env.DoChunk("""
				local ok, message = pcall(fail)
				return ok, message, pcall(error, reason)
				""", "test.lua"), false, "host error", false, reason);
		}

		[TestMethod]
		public void HandlerRunsBeforeHostFinallyAndIgnoresNestedCaughtErrors()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var cleaned = false;
			env["fail"] = new Action(() =>
			{
				try { throw new Exception("host error"); }
				finally { cleaned = true; }
			});
			env["cleaned"] = new Func<bool>(() => cleaned);
			TestResult(env.DoChunk("""
				local calls = 0
				local ok, during = xpcall(function()
					pcall(error, "caught")
					fail()
				end, function() calls = calls + 1 return cleaned() end)
				return ok, calls, during, cleaned()
				""", "test.lua"), false, 1, false, true);
		}

		[TestMethod]
		public void CallableTableErrorsPreserveIdentityAndNonCallableTablesFail()
			=> TestCode("""
				local reason = {}
				local f = setmetatable({}, {__call = function(self, arg) error(arg) end})
				local ok, e = pcall(f, reason)
				local invalid = pcall({}, 1)
				return ok, rawequal(reason, e), invalid
				""", false, true, false);

		[TestMethod]
		public void EquivalentHostArithmeticFailureUsesLuaWording()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["fail"] = new Action(() => throw new DivideByZeroException());
			TestResult(env.DoChunk("return pcall(fail)", "test.lua"), false, "attempt to divide by zero");
		}

		[TestMethod]
		public void NestedHandlersRestoreExceptionAfterSuccessAndFailure()
			=> TestCode("""
				local function handle()
					local outer = clr.exception
					local _, inner = xpcall(error, function() return clr.exception end, "inner")
					pcall(error, "ignored")
					local write = pcall(function() clr.exception = nil end)
					return outer ~= nil and inner ~= nil and outer ~= inner
						and not write and outer == clr.exception
				end
				local ok, good = xpcall(error, handle, "outer")
				xpcall(error, error, "fails")
				return ok, good, clr.exception == nil
				""", false, true, true);

		[TestMethod]
		public void CoroutineDoesNotInheritHandlerState()
			=> TestCode("""
				local function handle()
					local co = coroutine.create(function() return clr.exception == nil end)
					local ok, empty = coroutine.resume(co)
					return ok and empty and clr.exception ~= nil
				end
				return xpcall(error, handle, "outside")
				""", false, true);

		[TestMethod]
		public void ReenteringAnIndependentChunkHidesOuterError()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var other = lua.CreateEnvironment();
			env["isolated"] = new Func<bool>(() =>
				(bool)other.DoChunk("return clr.exception == nil", "other.lua")[0]);
			var result = env.DoChunk("""
				local ok, e = xpcall(error, function()
					if isolated() then return clr.exception end
				end, nil)
				return ok, e
				""", "test.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			Assert.IsInstanceOfType<LuaRuntimeException>(result[1]);
		}

		[TestMethod]
		public void DebugTracebackShowsTheOriginalFailureAndHonorsLevels()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local function failingFunction() error("boom", 0) end
				local ok, trace = xpcall(failingFunction, debug.traceback)
				local function currentFunction() return debug.traceback(nil, 2) end
				return ok, trace, currentFunction(), debug.traceback(123, 100000), debug.traceback(nil, 0)
				""", "test.lua");
			Assert.AreEqual(5, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.StartsWith((string)result[1], "boom\nstack traceback:");
			StringAssert.Contains((string)result[1], "failingFunction");
			Assert.IsFalse(((string)result[2]).Contains("currentFunction"));
			Assert.AreEqual("123\nstack traceback:", result[3]);
			StringAssert.Contains((string)result[4], "debug.traceback");
		}

		[TestMethod]
		public void DebugTracebackForwardsNonStringErrorsWithoutFormatting()
			=> TestCode("""
				local count = 0
				local item = setmetatable({}, {__tostring = function() count = count + 1 end})
				local ok, value = xpcall(error, debug.traceback, item)
				local bad = pcall(debug.traceback, "message", false)
				return ok, rawequal(item, value), count, bad, debug.traceback(false)
				""", false, true, 0, false, false);

		[TestMethod]
		public void DebuggerSourceInformationAppearsWhenAvailable()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env.DefaultCompileOptions = ExceptionCompileOptions;
			var result = env.DoChunk("""
				local function fail() error("boom", 0) end
				return xpcall(fail, debug.traceback)
				""", "source.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "source.lua:1");
		}

		[TestMethod]
		public void ClrTracebackShowsManagedCausesAndTheirBoundaries()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["throwHost"] = new Action(() => throw new AggregateException(
				new Exception("first"), new AggregateException(new Exception("second", new Exception("root")))));
			var result = env.DoChunk("""
				local function luaOrigin() throwHost() end
				local function handler() return clr.traceback() end
				return xpcall(luaOrigin, handler)
				""", "test.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			var trace = (string)result[1];
			StringAssert.Contains(trace, "luaOrigin");
			StringAssert.Contains(trace, "AggregateException");
			StringAssert.Contains(trace, "--- aggregate cause 1 ---");
			StringAssert.Contains(trace, "--- aggregate cause 2 ---");
			StringAssert.Contains(trace, "--- inner exception ---");
			StringAssert.Contains(trace, "Exception: root");
			Assert.IsFalse(trace.Contains("handler"));
			Assert.IsFalse(trace.Contains("LuaGlobal.ProtectedCall"));
			Assert.IsFalse(trace.Contains("LuaTable.InvokeDirect"));
		}

		[TestMethod]
		public void CurrentTracebackWorksAsAFirstClassFunction()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local trace = clr.traceback
				local function caller() return trace() end
				return caller()
				""", "test.lua");
			Assert.AreEqual(1, result.Count);
			StringAssert.Contains((string)result[0], "caller");
			Assert.IsFalse(((string)result[0]).Contains("LuaChunk.Run"));
			Assert.IsFalse(((string)result[0]).Contains("DynamicInvokeImpl"));
		}

		[TestMethod]
		public void ClrArraysAreSingleLuaArgumentsEvenInVarargHandlers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["payload"] = new[] { 1, 2, 3 };
			env["functions"] = new object[] { new Func<bool>(() => true) };
			env["length"] = new Func<int[], int>(values => values.Length);
			TestResult(env.DoChunk("""
				local callable = pcall(functions)
				local function count(...) return select("#", ...) end
				local ok, n = xpcall(error, count, payload)
				local success, m = pcall(count, payload)
				return callable, ok, n, success, m, length(payload)
				""", "test.lua"), false, false, 1, true, 1, 3);
		}

		[TestMethod]
		public void VoidMethodsReturnOnlyTheSuccessFlag()
			=> TestCode("""
				local keep = clr.System.GC.KeepAlive
				return select("#", pcall(keep, 1)), xpcall(keep, error, 1)
				""", 1, true);

		[TestMethod]
		public void HandlerCannotSuspendWhileTheClrIsDispatchingAnException()
			=> TestCode("""
				local seen = false
				local co = coroutine.create(function()
					return xpcall(error, function(e)
						if not seen then
							seen = true
							return coroutine.yield("inside")
						end
						return e
					end, 42)
				end)
				local started, ok, value = coroutine.resume(co)
				if coroutine.status(co) == "suspended" then coroutine.resume(co) end
				return started, ok, value
				""", true, false, "attempt to yield across a C-call boundary");

		private sealed class Unprintable
		{
			internal int Calls;
			public override string ToString()
			{
				Calls++;
				throw new InvalidOperationException();
			}
		}

		[TestMethod]
		public void ErrorDoesNotFormatHostValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var payload = new Unprintable();
			env["payload"] = payload;
			var result = env.DoChunk("return pcall(error, payload)", "test.lua");
			Assert.AreEqual(0, payload.Calls);
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			Assert.AreSame(payload, result[1]);
		}

		[TestMethod]
		public void ClrAndLuaDelegatesWithTheSameSignatureKeepTheirArrayConventions()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["payload"] = new object[] { 1, 2, 3 };
			env["host"] = new Func<object[], LuaResult>(values => new LuaResult(values.Length));
			TestResult(env.DoChunk("""
				local function count(...) return select("#", ...) end
				local _, luaCount = pcall(count, payload)
				local _, hostCount = pcall(host, payload)
				return luaCount, hostCount
				""", "test.lua"), 1, 3);
		}

		[TestMethod]
		public void CallableTableHandlersRunBeforeFinally()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var cleaned = false;
			env["host"] = new Action(() =>
			{
				try { throw new Exception(); }
				finally { cleaned = true; }
			});
			env["cleaned"] = new Func<bool>(() => cleaned);
			TestResult(env.DoChunk("""
				local t = setmetatable({}, {__call = function() host() end})
				return xpcall(t, cleaned)
				""", "test.lua"), false, false);
			Assert.IsTrue(cleaned);
		}

		[TestMethod]
		public void CallableTablesCanReceiveMoreThanFourteenArguments()
			=> TestCode("""
				local t = setmetatable({}, {__call = function(self, ...) return select("#", ...) end})
				return pcall(t, 1,2,3,4,5,6,7,8,9,10,11,12,13,14,15,16)
				""", true, 16);
	}
}
