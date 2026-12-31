using System;
using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaPropertyTests : TestHelper
	{
		public sealed class Rows(string label) : List<int>(new[] { 2, 4 })
		{
			public string InScope(string cell) => label + cell;
			[LuaProperty] public string Name() => label;
		}

		public struct Counter
		{
			public int Value;
			[LuaProperty] public int Increment() => ++Value;
			[LuaProperty] public int Increment<T>() => ++Value;
			[LuaProperty] public readonly int Current() => Value;
		}

		public sealed class Host(string id)
		{
			public int Calls;
			[LuaProperty] public string Value() => id + ++Calls;
			public string Value(int n) => "value" + n;
			[LuaProperty] public Rows Items() => new(Value());
			[LuaProperty] public Rows Query<T>() => new(Value() + typeof(T).Name);
			public string Query<T>(string text) => typeof(T).Name + text;
			[LuaProperty] public string Query<T, U>() => typeof(T).Name + typeof(U).Name;
			[LuaProperty] public string Label<T>() => Value() + typeof(T).Name;
			[LuaProperty] public string Mixed() => "ordinary";
			[LuaProperty] public string Mixed<T>() => typeof(T).Name;
			[LuaProperty] public string Optional(int i = 9) => Value() + i;
			[LuaProperty] public void Nothing() => Calls++;
			[LuaProperty] internal string Hidden() => Value();
			[LuaProperty] internal string Hidden<T>() => Label<T>();
			public string Plain() => Value();
			public string Plain<T>() => Label<T>();
			public Func<string> Callback => Value;
			public Func<string> this[int i] => Value;
			[LuaProperty] public Counter Snapshot() => new Counter { Value = 7 };
			[LuaProperty] public string StructOnly<T>() where T : struct => Label<T>();
			[LuaProperty] public LuaResult Pair() => new LuaResult(Value(), "second");
			[LuaProperty] public LuaResult GenericPair<T>() => new LuaResult(Value(), typeof(T).Name);
			public LuaResult Results => new LuaResult("first", "raw");
			public TypedIterationTests.Rows Views { get; } = new();
			[LuaProperty] public TypedIterationTests.Rows ReadViews() => Views;
		}

		[LuaProperty] public static ReadOnlySpan<char> Text() => "abc";
		[LuaProperty] internal static ReadOnlySpan<char> InternalText() => "abc";
		public static ReadOnlySpan<char> PlainText() => "abc";
		[LuaProperty] public static string StaticValue() => "static";
		[LuaProperty] public static string StaticName<T>() => typeof(T).Name;

		private static LuaResult Run(string code, bool typed = false)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["first"] = new Host("A");
			env["second"] = new Host("B");
			env["native"] = typeof(double);
			var declaration = typed ? "local h : LuaDLR.Test.LuaPropertyTests.Host = first" : "local h = first";
			return env.DoChunk(declaration + "\n" + code, "properties.lua");
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ReadsInvokeOnceAndKeepExplicitCalls(bool typed)
			=> TestResult(Run("""
				local value = h.Value
				local rows = h.Query[clr.int]
				return value, rows.Name, h.Value(h), h:Value(), h.Query[clr.string](h).Name,
					h.Value(h, 3), h.Query[clr.int](h, "!"), h.Calls, h.Label[native]
				""", typed), "A1", "A2Int32", "A3", "A4", "A5String", "value3", "Int32!", 5, "A6Double");

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ChainIndexAndIterateReturnedValues(bool typed)
			=> TestResult(Run("""
				local n = 0
				for item in h.Query[clr.int] do n = n + item end
				return n, h.Query[clr.string].Count, h.Query[clr.int]:InScope("!"),
					h.Items[0], h.Items.Name, h.Query[clr.string, clr.int], h.Calls
				""", typed), 6, 2, "A3Int32!", 2, "A5", "StringInt32", 5);

		[TestMethod]
		public void TypedReadKeepsTheReturnTypeForStackOnlyIteration()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, int>>("typed.lua", """
				for row in h.ReadViews do return row.Value end
				return 0
				""", "h");
			Assert.AreEqual(2, run(new Host("A")));
		}

		[TestMethod]
		[DataRow("return clr.LuaDLR.Test.LuaPropertyTests.Text.Length")]
		[DataRow("return clr.LuaDLR.Test.LuaPropertyTests.Text().Length")]
		[DataRow("local T <const> = clr.LuaDLR.Test.LuaPropertyTests; local text = T.Text; return text.Length")]
		public void StaticPropertyViewsStayTyped(string code)
			=> TestCode(code, 3);

		[TestMethod]
		public void StaticViewReadsRespectModuleVisibility()
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("return clr.LuaDLR.Test.LuaPropertyTests.InternalText.Length", "view.lua", null);
			TestResult(chunk.Run(lua.CreateEnvironment(typeof(Host).Assembly)), 3);
			Assert.ThrowsExactly<LuaRuntimeException>(() => chunk.Run(lua.CreateEnvironment()));
		}

		[TestMethod]
		public void StaticViewReadsRespectSandboxReplacements()
		{
			using var lua = new Lua();
			var replacement = new LuaTable { ["Text"] = "filtered" };
			var options = new LuaCompileOptions
			{
				DynamicSandbox = value => value is LuaType t && t.Type == typeof(LuaPropertyTests) ? replacement : value
			};
			var chunk = lua.CompileChunk("return clr.LuaDLR.Test.LuaPropertyTests.Text.Length", "view.lua", options);
			TestResult(chunk.Run(lua.CreateEnvironment()), 8);
		}

		[TestMethod]
		public void UnmarkedStaticViewRemainsAFunction()
			=> TestCode("return type(clr.LuaDLR.Test.LuaPropertyTests.PlainText)", "function");

		[TestMethod]
		public void StaticReadsAndExplicitCalls()
			=> TestCode("""
				local T = clr.LuaDLR.Test.LuaPropertyTests
				return T.StaticValue, T.StaticValue(), T.StaticName[clr.int], T.StaticName[clr.string]()
				""", "static", "static", "Int32", "String");

		[TestMethod]
		public void CachedRulesUseTheCurrentReceiverAndArgumentsOnce()
			=> TestResult(Run("""
				local log = ""
				local function receiver(h) log = log .. "r" return h end
				local function arg(t) log = log .. "t" return t end
				local function read(h, t) return receiver(h).Label[arg(t)] end
				return read(h, clr.int), read(second, clr.int), read(second, native), read(h, clr.int), log
				"""), "A1Int32", "B1Int32", "B2Double", "A2Int32", "rtrtrtrt");

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public void StoredGroupsAndExplicitSignaturesRemainCallable(bool typed)
			=> TestResult(Run("""
				local group = h.Query
				local closed = group[clr.int]
				local tbl = { Label = h.Label }
				local fromTable = tbl.Label[clr.int]
				local selected = h.Value : function()
				local generic = h.Query[clr.int] : function()
				return h.Calls, closed(h).Name, fromTable(h), selected(h), generic(h).Name, h.Calls
				""", typed), 0, "A1Int32", "A2Int32", "A3", "A4Int32", 4);

		[TestMethod]
		public void OnlyMarkedParameterlessNonVoidMethodsQualify()
			=> TestResult(Run("""
				local plain, generic = h.Plain, h.Plain[clr.string]
				local optional, nothing, callback = h.Optional, h.Nothing, h.Callback
				local t = { fn = callback }
				local saved = t.fn
				return h.Calls, plain(h), generic(h), optional(h), saved(), h.Calls
				"""), 0, "A1", "A2String", "A39", "A4", 4);

		[TestMethod]
		public void MethodValuesReturnedByIndexingStayCallable()
			=> TestResult(Run("""
				local indexed = h[0]
				local tbl = { Value = h.Value : function(), Query = h.Query }
				local saved = tbl.Value
				local closed = tbl.Query[clr.string]
				return h.Calls, indexed(), saved(h), closed(h).Name, h.Calls
				"""), 0, "A1", "A2", "A3String", 3);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void SnapshotReceiversKeepOrdinaryCallGuards(bool typed)
			=> TestResult(Run("""
				local snapshot = h.Snapshot
				local ordinary = pcall(function() return snapshot.Increment end)
				local generic = pcall(function() return snapshot.Increment[clr.int] end)
				return ordinary, generic, snapshot.Current
				""", typed), false, false, 7);

		[TestMethod]
		public void GenericConstraintsAreCheckedBeforeInvocation()
			=> TestResult(Run("""
				local function read(t) return h.StructOnly[t] end
				local bad = pcall(read, clr.string)
				return bad, h.Calls, read(clr.int), h.Calls
				"""), false, 0, "A1Int32", 1);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void ResultListsMatchExplicitCalls(bool typed)
			=> TestResult(Run("""
				local a, b = h.Pair
				local c, d = h.Pair(h)
				return a, b, c, d, h.Pair
				""", typed), "A1", "second", "A2", "second", "A3", "second");

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void OnlyOverloadedGroupsSupportIntegerSelection(bool typed)
			=> TestResult(Run("""
				local overloaded = h.Query[0]
				local ok, message = pcall(function() local bad = h.Label[0] return bad end)
				return ok, string.find(tostring(message), "Expected CLR type") ~= nil, overloaded ~= nil
				""", typed), false, true, true);

		[TestMethod]
		[DataRow(false, "h.Pair")]
		[DataRow(true, "h.Pair")]
		[DataRow(false, "h.GenericPair[clr.int]")]
		[DataRow(true, "h.GenericPair[clr.int]")]
		public void IndexingUsesTheFirstReturnValue(bool typed, string read)
			=> TestResult(Run($$"""
				return {{read}}[1], {{read}}(h)[1], ({{read}})[1], h.Results[1], h.Calls
				""", typed), '1', '2', '3', "raw", 3);

		[TestMethod]
		[DataRow(false, "h.Pair")]
		[DataRow(true, "h.Pair")]
		[DataRow(false, "h.GenericPair[clr.int]")]
		[DataRow(true, "h.GenericPair[clr.int]")]
		public void SingleAssignmentsKeepOnlyTheFirstReturnValue(bool typed, string read)
			=> TestResult(Run($$"""
				local v = {{read}}
				local w = {{read}}(h)
				local x
				x = {{read}}
				local left, right = {{read}}, {{read}}
				return v[0], w[0], x[0], left[0], right[0], h.Calls
				""", typed), 'A', 'A', 'A', 'A', 'A', 5);

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void GenericResultListsStillExpandInTailPosition(bool typed)
			=> TestResult(Run("""
				local a, b = h.GenericPair[clr.int]
				return a, b, h.GenericPair[clr.string]
				""", typed), "A1", "Int32", "A2", "String");

		[TestMethod]
		public void BracketsSelectTheGenericOverload()
			=> TestResult(Run("return h.Mixed, h.Mixed[clr.string], h.Mixed[clr.int](h)"), "ordinary", "String", "Int32");

		[TestMethod]
		public void RebindingRespectsTheCallingModule()
		{
			using var lua = new Lua();
			var owner = lua.CreateEnvironment(typeof(Host).Assembly);
			var other = lua.CreateEnvironment();
			var host = new Host("A");
			owner["h"] = other["h"] = host;
			var chunk = lua.CompileChunk("return h.Hidden, h.Hidden[clr.int]", "visibility.lua", null);
			TestResult(chunk.Run(owner), "A1", "A2Int32");
			Assert.ThrowsExactly<LuaRuntimeException>(() => chunk.Run(other));
			Assert.AreEqual(2, host.Calls);
			TestResult(chunk.Run(owner), "A3", "A4Int32");
		}
	}
}
