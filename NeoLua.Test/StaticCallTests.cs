using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class StaticCallTests : TestHelper
	{
		public sealed class Example
		{
			public static int Twice(int value) => 2 * value;
			public static Func<int, int> Triple => value => 3 * value;
			public static int Length(ReadOnlySpan<char> text) => text.Length;
			public static void Ignore(int value) { }
			public static void Ignore(ReadOnlySpan<char> text) { }
			public int Read() => 5;
		}

		[TestMethod]
		[DataRow("return clr.System.IO.Path:Combine('a', 'b')")]
		[DataRow("local Path = clr.System.IO.Path; return Path:Combine('a', 'b')")]
		[DataRow("local Path <const> = clr.System.IO.Path; return Path:Combine('a', 'b')")]
		[DataRow("local Path <const> = clr.System.IO.Path; local dir = 'a'; return Path:Combine(dir, 'b')")]
		[DataRow("local obj = clr.LuaDLR.Test.StaticCallTests.Example(); return obj:Twice(3)")]
		[DataRow("local obj = clr.LuaDLR.Test.StaticCallTests.Example(); return obj.Twice(3)")]
		public void WrongReceiverCannotCallStaticMethods(string code)
			=> TestCode($$"""
				local ok, message = pcall(function() {{code}} end)
				return ok, type(message)
				""", false, "string");

		[TestMethod]
		[DataRow("local Path = clr.System.IO.Path")]
		[DataRow("local Path <const> = clr.System.IO.Path")]
		public void DotCallsWithTypedAndDynamicArguments(string declaration)
			=> TestCode($$"""
				{{declaration}}
				local a = 'a'
				return Path.Combine('a', 'b'), Path.Combine(a, 'b')
				""", System.IO.Path.Combine("a", "b"), System.IO.Path.Combine("a", "b"));

		[TestMethod]
		[DataRow("local E <const> = clr.LuaDLR.Test.StaticCallTests.Example; return E.Length(v)")]
		[DataRow("return clr.LuaDLR.Test.StaticCallTests.Example.Length(v)")]
		public void StaticDotCallsCanTakeScopedViews(string code)
		{
			using var lua = new Lua();
			var f = lua.CreateLambda<Func<ReadOnlySpan<char>, int>>("static.lua", code, "v");
			Assert.AreEqual(3, f("abc"));
		}

		[TestMethod]
		public void ViewOverloadDoesNotChangeOrdinaryVoidCallResults()
		{
			TestCode("return clr.LuaDLR.Test.StaticCallTests.Example.Ignore(1)");
			TestCode("return (clr.LuaDLR.Test.StaticCallTests.Example.Ignore(1))", NullResult);
		}

		[TestMethod]
		[DataRow("obj:Twice(3)")]
		[DataRow("obj.Twice(3)")]
		public void TypedInstanceDoesNotExposeStaticMethods(string call)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk($$"""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local obj : E = E()
				return {{call}}
				""", "static.lua", null));
		}

		[TestMethod]
		public void DelegatePropertyConstructorAndTypeObjectStillWork()
			=> TestCode("""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local n = 3
				return E.Triple(2), E.Triple(n), E():Read(), E:GetType()
				""", 6, 9, 5, typeof(Example));

		[TestMethod]
		public void LuaTablesAndLibrariesKeepTheirCallSemantics()
			=> TestCode("""
				local t = {n = 2}
				function t.f(x) return x + 1 end
				function t:g(x) return self.n + x end
				return t.f(3), t:g(3), string.format('%d', 7), string.gsub('abc', 'b', 'X')
				""", 4, 5, "7", "aXc", 1);
	}
}
