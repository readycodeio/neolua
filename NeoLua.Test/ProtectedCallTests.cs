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
	}
}
