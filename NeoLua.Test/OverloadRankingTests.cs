using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class OverloadRankingTests : TestHelper
	{
		[TestMethod]
		public void ArrayBindsToEnumerableWithoutSupplyingASelector()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { 4, -2, 9 };
			TestResult(env.DoChunk("""
				local sum = clr.System.Linq.Enumerable.Sum
				return clr.System.Linq.Enumerable.Sum(xs), sum(xs)
				""", "sum.lua"), 11, 11);
		}

		public static string Exact(object x) => "object";
		public static string Exact(string x) => "string";
		public static string Specific(object x) => "object";
		public static string Specific(IEnumerable<int> x) => "sequence";
		public static string Inferred(object x) => "object";
		public static string Inferred<T>(T x) => typeof(T).Name;
		public static string Concrete<T>(T x) => "generic";
		public static string Concrete(string x) => "concrete";
		public static string Required(string x, int n) => "missing";
		public static string Required(object x, int n = 7) => "optional" + n;
		public static string Default(object x) => "object";
		public static string Default(string x, int n = 7) => "optional" + n;
		public static string Expanded(params object[] xs) => "objects";
		public static string Expanded(params string[] xs) => "strings" + xs.Length;
		public static string Fixed(params string[] xs) => "params";
		public static string Fixed(string x) => "fixed";
		public static string Number(double x) => "double";
		public static string Number(long x) => "long";
		public static string Signed(uint x) => "unsigned";
		public static string Signed(long x) => "long";

		[TestMethod]
		[DataRow("Exact", "string")]
		[DataRow("Specific", "sequence")]
		[DataRow("Inferred", "String")]
		[DataRow("Concrete", "concrete")]
		[DataRow("Required", "optional7")]
		[DataRow("Default", "optional7")]
		[DataRow("Expanded", "strings2")]
		[DataRow("Fixed", "fixed")]
		[DataRow("Number", "long")]
		[DataRow("Signed", "long")]
		public void CallsAndStoredMethodsChooseTheBetterOverload(string name, string expected)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["x"] = name switch
			{
				"Specific" => new[] { 1, 2 },
				"Number" or "Signed" => -2,
				_ => "abc"
			};
			var args = name == "Expanded" ? "x, x" : "x";
			TestResult(env.DoChunk($$"""
				local T = clr.LuaDLR.Test.OverloadRankingTests
				local f = T.{{name}}
				return T.{{name}}({{args}}), f({{args}})
				""", "ranking.lua"), expected, expected);
		}

		public static string Pack(int a, int b) => "two";
		public static string Pack(params object[] args) => args.Length + ":" + args[0].GetType().Name;

		[TestMethod]
		public void ArrayArgumentsMatchParamsInNormalOrExpandedForm()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { 1, 2 };
			env["ss"] = new[] { "one", "two" };
			TestResult(env.DoChunk("""
				local f = clr.LuaDLR.Test.OverloadRankingTests.Pack
				return f(xs), f(ss), f(1, 2)
				""", "params.lua"), "1:Int32[]", "2:String", "two");
		}

		public static string Nested<T>(T x) => "plain";
		public static string Nested<T>(T[] x) => "array";

		[TestMethod]
		public void MoreSpecificGenericDeclarationBreaksIdentityTie()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { 1, 2 };
			TestResult(env.DoChunk("return clr.LuaDLR.Test.OverloadRankingTests.Nested(xs)", "generic.lua"), "array");
		}

		public sealed class GenericHost<T>
		{
			public string Select(T x) => "type parameter";
			public string Select(string x) => "string";
		}

		[TestMethod]
		public void ClosingATypePreservesTheMoreSpecificDeclaration()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new GenericHost<string>();
			TestResult(env.DoChunk("return host:Select('abc')", "generic.lua"), "string");
		}

		public static string ArrayType(uint[] values) => "uint[]";
		public static string ArrayType(object values) => "object";
		public static string SequenceType(IEnumerable<uint> values) => "unsigned sequence";
		public static string SequenceType(object values) => "object";

		[TestMethod]
		public void ArrayReinterpretationIsNotACSharpConversion()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["xs"] = new[] { -1, 2 };
			TestResult(env.DoChunk("""
				local T = clr.LuaDLR.Test.OverloadRankingTests
				return T.ArrayType(xs), T.SequenceType(xs)
				""", "array.lua"), "object", "object");
		}

		[TestMethod]
		public void ExpandedNilUsesTheSameConversionAsDirectNil()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["value"] = new object();
			TestResult(env.DoChunk("""
				local f = clr.LuaDLR.Test.OverloadRankingTests.Exact
				local function identity(x) return x end
				local function run(x) return f(identity(x)) end
				return f(nil), run(nil), run(value), run(nil)
				""", "nil.lua"), "string", "string", "object", "string");
		}

		public static string Named(object text) => "object";
		public static string Named(string text, params int[] numbers) => text + numbers.Length;

		[TestMethod]
		public void OmittedParamsWithNamedArgumentsUsesAnEmptyArray()
			=> TestCode("return clr.LuaDLR.Test.OverloadRankingTests.Named(text='x')", "x0");

		public sealed class Host
		{
			public int[] Values { get; } = { 1, 2 };
			public string ArrayIdentity(object value) => "object";
			public string ArrayIdentity(int[] value) => ReferenceEquals(value, Values) ? "same" : "copy";
			public string Pack(params int[] xs) => ReferenceEquals(xs, Values) ? "same" : string.Join(",", xs);
			public string Pack(object value) => "object";
			public string Pack(int value) => "int";
			public string Prefix(string prefix, params int[] xs) => prefix + Pack(xs);
			public int Calls { get; private set; }
			public string[] MakeStrings()
			{
				Calls++;
				return new[] { "one" };
			}

			public int Count(params object[] xs) => xs.Length;
			public string Select(long x) => "instance";
		}

		[TestMethod]
		public void OrdinaryArrayParameterPreservesIdentityFromExpandedLuaResult()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local function array() return host.Values end
				return host:ArrayIdentity(host.Values), host:ArrayIdentity((array())), host:ArrayIdentity(array())
				""", "array.lua"), "same", "same", "same");
		}

		[TestMethod]
		public void ExpandedResultsPreserveNormalArrayFormAndIdentity()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local calls = 0
				local function array() calls = calls + 1 return host.Values end
				local function values() return 1, 2 end
				local function prefixed() return 'p', host.Values end
				return host:Pack(array()), host:Pack(values()), host:Prefix(prefixed()), calls
				""", "params.lua"), "same", "1,2", "psame", 1);
		}

		[TestMethod]
		public void TypedArrayExpressionRunsOnceWhenPassedToParams()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local h : LuaDLR.Test.OverloadRankingTests.Host = host
				local n = h:Count(h:MakeStrings())
				return n, h.Calls
				""", "params.lua"), 1, 1);
		}

		[TestMethod]
		public void ApplicableInstanceMemberWinsBeforeConsideringExtensions()
		{
			LuaType.RegisterTypeExtension(typeof(RankingExtensions));
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("return host:Select(1), host:Select('text')", "extensions.lua"), "instance", "text");
		}

		public static string Both(string x, object y) => "left";
		public static string Both(object x, string y) => "right";

		[TestMethod]
		public void BetterConversionsOnDifferentArgumentsAreAmbiguous()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local T = clr.LuaDLR.Test.OverloadRankingTests
				return pcall(function() return T.Both("a", "b") end)
				""", "ambiguous.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "ambiguous");
		}
	}

	public static class RankingExtensions
	{
		public static string Select(this OverloadRankingTests.Host host, int x) => "extension";
		public static string Select(this OverloadRankingTests.Host host, string x) => "text";
	}
}
