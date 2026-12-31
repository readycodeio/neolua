using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ArgumentAnnotationSyntaxTests
	{
		public sealed class Host
		{
			public int Calls;
			public int Next() => ++Calls;
			public int Count(long a) => 1;
			public int Count(long a, int b) => 2;
			public string Pick(int n) => "int:" + n;
			public string Pick(long n) => "long:" + n;
			public string Pair(int left, long right) => "right:" + left + ":" + right;
			public string Pair(long left, int right) => "left:" + left + ":" + right;
			public string Generic<T>(int n) => typeof(T).Name + ":int";
			public string Generic<T>(long n) => typeof(T).Name + ":long";
			public int Change(ref int n, in int same) { n++; return same; }
		}

		[TestMethod]
		[DataRow("local h = host")]
		[DataRow("local h : LuaDLR.Test.ArgumentAnnotationSyntaxTests.Host = host")]
		public void LiteralLocalAndClosedGenericArgumentsCarryAnnotations(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk($$"""
				{{declaration}}
				local T <const> = clr.long
				local x = 123
				local f = h.Pick
				return h:Pick(123 : clr.int), h:Pick(x : clr.long), f(h, x : T),
					h.Generic[clr.int](h, x : clr.long), h:Pick(x)
				""", "annotation.lua");
			CollectionAssert.AreEqual(new object[] { "int:123", "long:123", "long:123", "Int32:long", "int:123" }, result.Values);
		}

		[TestMethod]
		public void NamedArgumentsAndExpressionsKeepTheirSourceOrderAndRunOnce()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk("""
				local a = host:Pair(host:Next() + 2 : long, 4)
				local b = host:Pair(right = host:Next() : clr.long, left = 5 : System.Int32)
				return a, b
				""", "named.lua");
			CollectionAssert.AreEqual(new object[] { "left:3:4", "right:5:2" }, result.Values);
			Assert.AreEqual(2, host.Calls);
		}

		[TestMethod]
		public void AnAnnotatedFinalArgumentUsesOnlyOneResult()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local function many() return 1, 2 end
				local function count(...) return host:Count(... : long) end
				return host:Count(many() : long), count(1, 2), host:Count(many())
				""", "single.lua");
			CollectionAssert.AreEqual(new object[] { 1, 1, 2 }, result.Values);
		}

		[TestMethod]
		public void AnnotatedReferencesAndReadonlyAliasesKeepTheSameLocal()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local x = 2
				local observed = host:Change(ref x : clr.int, x : int)
				return observed, x
				""", "ref.lua");
			CollectionAssert.AreEqual(new object[] { 3, 3 }, result.Values);
		}

		[TestMethod]
		public void ColonCallsStillAcceptParenthesesStringAndTableShorthandInsideArguments()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local t = {}
				function t:wrap(x) return x end
				local function join(x, y, z) return x .. y .. z end
				return join(t:wrap("a"), t:wrap "b", t:wrap {"c"}[1])
				""", "colon.lua");
			CollectionAssert.AreEqual(new object[] { "abc" }, result.Values);
		}

		[TestMethod]
		[DataRow("return 3 : clr.int")]
		[DataRow("return (3 : int)")]
		[DataRow("return f(3 : NoSuchTypeForThisTest)")]
		public void InvalidAnnotationsAreDiagnosedAtCompileTime(string code)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "diagnostic.lua", null));
		}

		[TestMethod]
		public void AnnotatedCallsCannotMoveScopedValuesToDynamicStorage()
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CreateLambda<Func<Func<object, LuaResult>, NativeViewTests.View, LuaResult>>(
				"scope.lua", "return f(v : object)", "f", "v"));
			StringAssert.Contains(error.Message, "scoped view");
		}

		[TestMethod]
		public void ScopedViewsCannotBeArgumentAnnotations()
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(
				"return f(x : LuaDLR.Test.NativeViewTests.View)", "scope.lua", null));
			StringAssert.Contains(error.Message, "scoped view");
		}
	}
}
