using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class CompiledFunctionTests
	{
		[TestMethod]
		public void CompiledChunkReportsPositiveILSize()
		{
			using var lua = new Lua();
			var small = lua.CompileChunk("return 1", "small.lua", null);
			var large = lua.CompileChunk("local a = x + 1; return a, a * x, a - 1", "large.lua", null);
			Assert.IsTrue(small.Size > 0, $"Expected IL for a compiled chunk, got {small.Size}");
			Assert.IsTrue(large.Size > small.Size);
		}

		// Code and bound state travel separately. Rebind the body to a compatible
		// closure, without treating any serialized input as executable IL.
		private static Delegate Reemit(Delegate function, object target)
		{
			var method = function.Method;
			var body = ReadyM.Emit.ILMethod.Read(method);
			var copy = body.Emit(method.Name, method.Module).CreateDelegate(function.GetType(), target);
			Assert.AreNotSame(method, copy.Method);
			return LuaEmit.RegisterLuaFunction(copy);
		}

		[TestMethod]
		public void RoundTripsMultipleResultsAndDynamicArithmetic()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var f = (Delegate)env.DoChunk("return function(x) return x * 2, x + 1, nil end", "math.lua")[0];
			env["copy"] = Reemit(f, f.Target);
			var results = env.DoChunk("return copy(20)", "invoke.lua");
			Assert.AreEqual(3, results.Count);
			Assert.AreEqual("40", results[0].ToString());
			Assert.AreEqual("21", results[1].ToString());
			Assert.IsNull(results[2]);
		}

		[TestMethod]
		public void RebindingDoesNotRetainTheOriginalUpvalue()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var factory = (Delegate)env.DoChunk(
				"return function(n) return function() n = n + 1; return n end end", "counter.lua")[0];
			Delegate Make(int n) => (Delegate)((LuaResult)factory.DynamicInvoke(n))[0];
			var first = Make(2);
			var second = Make(12);
			env["first"] = first;
			env["second"] = second;
			env["copy"] = Reemit(first, second.Target);
			env.DoChunk("assert(copy() == 13); assert(first() == 3); assert(second() == 14)", "check.lua");
		}

		[TestMethod]
		[DataRow("return function(s : string) return s:Substring(1) end", "assert(copy('xhello') == 'hello')")]
		[DataRow("return function(flag) if flag then return 'yes' else return 'no' end end", "assert(copy(true) == 'yes' and copy(false) == 'no')")]
		[DataRow("return function(n) return function() return n end end", "assert(copy(42)() == 42)")]
		[DataRow("return function(x) local v <close> = x; return 42 end",
			"local n = 0; local t = setmetatable({}, {__close = function() n = n + 1 end}); assert(copy(t) == 42 and n == 1)")]
		[DataRow("return function(x) local v <close> = x; error('failed') end",
			"local n = 0; local t = setmetatable({}, {__close = function() n = n + 1 end}); assert(not pcall(copy, t) and n == 1)")]
		public void RoundTripsLuaFunctions(string source, string check)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var function = (Delegate)env.DoChunk(source, "source.lua")[0];
			env["copy"] = Reemit(function, function.Target);
			env.DoChunk(check, "check.lua");
		}
	}
}
