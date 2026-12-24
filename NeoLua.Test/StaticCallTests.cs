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
			public static string Concat(ReadOnlySpan<char> left, ReadOnlySpan<char> right) => string.Concat(left, right);
			public static int Optional(ReadOnlySpan<char> text = default) => text.Length;
			public static ReadOnlySpan<char> Echo(ReadOnlySpan<char> text) => text;
			public static void ByRef(ref ReadOnlySpan<char> text) { }
			public static int Writable(Span<char> text) => text.Length;
			public static int Bytes(ReadOnlySpan<byte> text) => text.Length;
			public static bool SameStorage(string original, ReadOnlySpan<char> text) => original.AsSpan() == text;
			public static string Exact(string text) => "string";
			public static string Exact(ReadOnlySpan<char> text) => "span";
			public static string Pick(object text) => "object";
			public static string Pick(ReadOnlySpan<char> text) => "span";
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
		[DataRow("local text : string = 'abXba'; return text:Trim('ab')")]
		[DataRow("local text = 'abXba'; return text:Trim('ab')")]
		[DataRow("local text : string = 'abXba'; local chars = 'ab'; return text:Trim(chars)")]
		[DataRow("local text : string = 'abXba'; return text:Trim(trimChars='ab')")]
		public void StringTrimUsesTheWholeCharacterSet(string code)
			=> TestCode(code, "X");

		[TestMethod]
		public void ExpandedStringsProduceSpansOnlyAtTheCall()
			=> TestCode("""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local text : string = 'abXba'
				local calls = 0
				local function chars() calls = calls + 1 return 'ab' end
				local function pair() return text, text end
				local function pick(value)
					local function result() return value end
					return E.Pick(result())
				end
				return text:Trim(chars()), calls, E.SameStorage(pair()), pick('a'), pick(1), pick('b')
				""", "X", 1, true, "span", "object", "span");

		[TestMethod]
		public void OptionalSpanAllowsAnOmittedArgument()
			=> TestCode("""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local function empty() return end
				return E.Optional(), E.Optional('ab'), E.Optional(empty())
				""", 0, 2, 0);

		[TestMethod]
		public void TypedDelegateAcceptsADynamicString()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Func<ReadOnlySpan<char>, int>, object, int>>(
				"delegate.lua", "return length(value)", "length", "value");
			Assert.AreEqual(3, run(Example.Length, "abc"));
			Assert.ThrowsExactly<LuaRuntimeException>(() => run(Example.Length, 123));
		}

		[TestMethod]
		[DataRow("E.Length(text=values())", 1)]
		[DataRow("E.Length(text=...)", 1)]
		[DataRow("concat(..., 'c')", "ac")]
		[DataRow("pick(text=...)", "span")]
		[DataRow("E.Concat(values(), 'c')", "ac")]
		[DataRow("concat(values(), 'c')", "ac")]
		[DataRow("E.Pick(text=values())", "span")]
		[DataRow("pick(text=values())", "span")]
		public void NamedAndNonfinalArgumentsTakeOnlyTheFirstString(string call, object expected)
			=> TestCode($$"""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local concat, pick = E.Concat, E.Pick
				local function values() return 'a', 'b' end
				local function run(...) return {{call}} end
				return run('a', 'b')
				""", expected);

		[TestMethod]
		public void TypedDelegateReadsTheFirstNonfinalResult()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Func<ReadOnlySpan<char>, ReadOnlySpan<char>, string>, string>>(
				"delegate.lua", "local function values() return 'a', 'b' end return concat(values(), 'c')", "concat");
			Assert.AreEqual("ac", run(Example.Concat));
		}

		[TestMethod]
		public void StringSpanArgumentsUseOriginalStorage()
			=> TestCode("""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local text : string = 'a😀b'
				local value = text
				local f = E.Length
				return E.SameStorage(text, text), E.SameStorage(text=value, original=value), f(value)
				""", true, true, 4);

		[TestMethod]
		public void StringSpanOverloadsMatchCSharp()
			=> TestCode("""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				local value = 'abc'
				return E.Exact('abc'), E.Exact(value), E.Pick('abc'), E.Pick(value)
				""", Example.Exact("abc"), Example.Exact("abc"), Example.Pick("abc"), Example.Pick("abc"));

		[TestMethod]
		[DataRow("E.Writable('abc')")]
		[DataRow("E.Bytes('abc')")]
		[DataRow("E.Length(123)")]
		[DataRow("E.Length(nil)")]
		[DataRow("E.Length()")]
		[DataRow("E.Echo('abc')")]
		[DataRow("E.ByRef('abc')")]
		[DataRow("E.Length((function() return 1 end)())")]
		[DataRow("E.Length((function() return end)())")]
		public void StringSpanConversionRejectsUnsupportedArguments(string call)
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk($$"""
				local E <const> = clr.LuaDLR.Test.StaticCallTests.Example
				return pcall(function() return {{call}} end)
				""", "span.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "scoped view");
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
