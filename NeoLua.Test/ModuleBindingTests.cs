using System;
using System.IO;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuleBindingTests
	{
		public class Counter
		{
			public int Step(int i) => i + 1;
			public int Pick(long i) => (int)i + 1;
			internal int Pick(int i) => i + 2;
		}

		private sealed class Calls : ExpressionVisitor
		{
			internal int Checks, DirectCalls, NestedChecks;
			private int depth;

			protected override Expression VisitLambda<T>(Expression<T> node)
			{
				depth++;
				var result = base.VisitLambda(node);
				depth--;
				return result;
			}

			protected override Expression VisitMethodCall(MethodCallExpression node)
			{
				if (node.Method.DeclaringType == typeof(LuaMemberAccess) && node.Method.Name == nameof(LuaMemberAccess.HasInternals))
				{
					Checks++;
					if (depth > 1)
						NestedChecks++;
				}
				if (node.Method.DeclaringType == typeof(Counter))
					DirectCalls++;
				return base.VisitMethodCall(node);
			}
		}

		[TestMethod]
		[DataRow("local c = host")]
		[DataRow("local c : LuaDLR.Test.ModuleBindingTests.Counter = host")]
		public void DebugUpvaluesExposeScriptLocalsOnly(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment(typeof(Counter).Assembly);
			env["host"] = new Counter();
			var callback = (Delegate)env.DoChunk($$"""
				{{declaration}}
				return function() return c:Pick(1) end
				""", "callback.lua")[0];

			Assert.IsInstanceOfType<Counter>(Lua.RtGetUpValue(callback, 1)[1]);
			Assert.AreEqual(0, Lua.RtGetUpValue(callback, 2).Count);
			Assert.IsNull(Lua.RtSetUpValue(callback, 2, null));
		}

		[TestMethod]
		public void LoadedChunkHasOnlyItsEnvironmentAsAnEditableUpvalue()
		{
			using var lua = new Lua();
			var owner = lua.CreateEnvironment(typeof(Counter).Assembly);
			var other = lua.CreateEnvironment();
			other["host"] = new Counter();
			var callback = (Delegate)owner.DoChunk("return load('return host:Pick(1)')", "loader.lua")[0];
			Assert.IsNotNull(Lua.RtSetUpValue(callback, 1, other));
			Assert.AreEqual(0, Lua.RtGetUpValue(callback, 2).Count);
			Assert.IsNull(Lua.RtSetUpValue(callback, 3, other));
			Assert.AreEqual(3, ((Func<object[], LuaResult>)callback)(Array.Empty<object>())[0]);
		}

		[TestMethod]
		[DataRow("Step", 0)]
		[DataRow("Pick", 1)]
		public void PrecomputeTypedCallsAndCheckAccessOnlyAtChunkEntry(string name, int expectedChecks)
		{
			using var lua = new Lua();
			using var lexer = LuaLexer.Create("calls.lua", new StringReader($$"""
				local c : LuaDLR.Test.ModuleBindingTests.Counter = host
				return function(i:int):int
					i = c:{{name}}(i)
					return c:{{name}}(i)
				end
				"""));
			var tree = Neo.IronLua.Parser.ParseChunk(lua, new LuaCompileOptions(), true, lexer, null, typeof(LuaResult), null);
			var calls = new Calls();
			calls.Visit(tree);
			Assert.IsTrue(calls.DirectCalls >= 2);
			Assert.AreEqual(expectedChecks, calls.Checks);
			Assert.AreEqual(0, calls.NestedChecks);
		}
	}
}
