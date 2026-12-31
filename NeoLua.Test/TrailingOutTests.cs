using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TrailingOutTests
	{
		public readonly record struct Key(int Number);

		public delegate void Splitter(out string a, out string b);
		public delegate void Measure(string text, out int length);
		public delegate void Label(int n, out string label);
		public delegate void MeasureView(ReadOnlySpan<char> text, string tag, out int length);
		public delegate void OffsetView(ReadOnlySpan<char> text, int bias, out int length);

		public struct Counter
		{
			public int Value;
			public int Next(out int before) { before = Value; return ++Value; }
			public int Next(int step, out int before) { before = Value; return Value += step; }
		}

		public sealed class Host
		{
			public int Calls;
			public Counter Counter;
			public void Measure(ReadOnlySpan<char> text, string tag, out int length) { Calls++; length = text.Length + tag.Length; }
			public void Length(ReadOnlySpan<char> text, int bias, out int length) { Calls++; length = text.Length + bias; }
			public void LabelView(ReadOnlySpan<char> text, object tag, out string kind) { Calls++; kind = "object"; }
			public void LabelView(ReadOnlySpan<char> text, string tag, out string kind) { Calls++; kind = "string"; }
			public void Advance(ref Counter counter, out Counter copy) { Calls++; counter.Value++; copy = counter; }
			public void Nullable(out int? value) { Calls++; value = null; }
			public void Unsafe(string key, out ReadOnlySpan<char> view) { Calls++; view = key; }
			public void Unsafe(object key, out string value) { Calls++; value = "safe"; }
			public void Number(int n, out string value) { Calls++; value = "small"; }
			public void Number(long n, out string value) { Calls++; value = "wide"; }
			public string Select(short n, out int x) { Calls++; x = n; return "explicit"; }
			public string Select(int n, ref int x, out int y) { Calls++; y = x += n; return "adapted"; }
			public string Store(ref int x) { Calls++; x++; return "int"; }
			public string Store(ref long x, out long y) { Calls++; y = ++x; return "long"; }
			public void Same(ref int x, in int y, out int seen) { Calls++; x++; seen = y; }

			public bool Find(int id, out Key key) { Calls++; key = new(id); return true; }
			public bool Both(int n, out int x, out string text) { Calls++; x = n; text = null; return false; }
			public void Split(out string a, out string b) { Calls++; a = "a"; b = "b"; }
			public void Single(out string a) { Calls++; a = "one"; }
			public void Middle(out int x, string text, out string y) { Calls++; x = text.Length; y = text; }
			public void Write(ref int x, out int y) { Calls++; y = ++x; }
			public void Update([In, Out] ref int x) { Calls++; x++; }
			public void View(out ReadOnlySpan<char> value) { Calls++; value = "unsafe"; }
			public bool Echo<T>(T key, out T value) { Calls++; value = key; return true; }
			public void Create<T>(out T value) where T : struct { Calls++; value = default; }
			public string Narrow(short n) { Calls++; return "normal"; }
			public string Narrow(int n, out int x) { Calls++; x = n; return "adapted"; }
			public string Missing(int n, int x) { Calls++; return "normal"; }
			public string Missing(int n, out int x) { Calls++; x = n; return "adapted"; }
			public string Text(string s) { Calls++; return "normal"; }
			public string Text(int n, out int x) { Calls++; x = n; return "adapted"; }
			public string Parse(int n) { Calls++; return "normal"; }
			public string Parse(string s, out string x) { Calls++; x = s; return "adapted"; }
			public string Choice(DateTime date) { Calls++; return "date"; }
			public string Choice(string x, out int n) { Calls++; n = 1; return "adapted"; }
			public string Wide(object x) { Calls++; return "normal"; }
			public string Wide(string x, out int n) { Calls++; n = 1; return "adapted"; }
			public string Optional(string x, int n = 2) { Calls++; return "normal"; }
			public string Optional(string x, out int n) { Calls++; n = 1; return "adapted"; }
			public string Many(params string[] x) { Calls++; return "normal"; }
			public string Many(string x, out int n) { Calls++; n = 1; return "adapted"; }
			public void Rank(object x, out string y) { Calls++; y = "object"; }
			public void Rank(string x, out string y) { Calls++; y = "string"; }
			public void Tie(string x, out int n) { Calls++; n = 1; }
			public void Tie(string x, out string s) { Calls++; s = x; }
			public void Ambiguous(IConvertible x) => Calls++;
			public void Ambiguous(IComparable x) => Calls++;
			public void Ambiguous(string x, out int n) { Calls++; n = 1; }
			public void Fail(object x) { Calls++; throw new InvalidOperationException(); }
			public void Fail(string x, out int n) { Calls++; n = 1; }
			public void ThrowAfterWrite(ref int x, out int n) { Calls++; x++; throw new InvalidOperationException(); }
		}

		private static void Check(string code, int calls, params object[] expected)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["h"] = host;
			env["split"] = new Splitter(host.Split);
			var result = env.DoChunk(code, "outputs.lua");
			CollectionAssert.AreEqual(expected, result.Values);
			Assert.AreEqual(calls, host.Calls);
		}

		[TestMethod]
		[DataRow("h:Both(7)")]
		[DataRow("h:Both(n = 7)")]
		[DataRow("h.Both(h, 7)")]
		[DataRow("typed:Both(7)")]
		public void PreservesCountFalseAndTrailingNil(string call)
			=> Check($"local typed : LuaDLR.Test.TrailingOutTests.Host = h return {call}", 1, false, 7, null);

		[TestMethod]
		public void StaticOverloads()
			=> Check("return clr.int.TryParse('25')", 0, true, 25);

		[TestMethod]
		[DataRow("h:Narrow(2)")]
		[DataRow("h:Missing(2)")]
		[DataRow("h:Text(2)")]
		[DataRow("h:Parse('7')")]
		public void OrdinaryLuaBindingStillWins(string call)
			=> Check($"return {call}", 1, "normal");

		[TestMethod]
		public void OrdinaryConversionFailureDoesNotRetry()
			=> Check("local ok = pcall(function() h:Choice('abc') end) return ok", 0, false);

		[TestMethod]
		public void DelegateOutputs()
			=> Check("return split()", 1, "a", "b");

		[TestMethod]
		[DataRow("local function run(x) return f(x) end return run('ok')")]
		[DataRow("local function argument() return 'ok' end return f(argument())")]
		[DataRow("local function run(...) return f(...) end return run('ok')")]
		public void TypedDelegateBindsRuntimeInputs(string code)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["measure"] = new Measure((string text, out int length) => length = text.Length);
			var result = env.DoChunk("local f : LuaDLR.Test.TrailingOutTests.Measure = measure " + code, "measure.lua");
			CollectionAssert.AreEqual(new object[] { 2 }, result.Values);
		}

		[TestMethod]
		public void TypedDelegateBindsComputedInteger()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Label, LuaResult>>("label.lua", "return f(1 + 1)", "f");
			var result = run((int n, out string label) => label = n.ToString());
			CollectionAssert.AreEqual(new object[] { "2" }, result.Values);
		}

		[TestMethod]
		[DataRow("h:Measure(text, tag)")]
		[DataRow("f(text, tag)")]
		public void ScopedInputWithDynamicArgument(string call)
		{
			using var lua = new Lua();
			var host = new Host();
			var run = lua.CreateLambda<Func<Host, MeasureView, ReadOnlySpan<char>, object, LuaResult>>(
				"view.lua", "return " + call, "h", "f", "text", "tag");
			CollectionAssert.AreEqual(new object[] { 6 }, run(host, host.Measure, "abc", "tag").Values);
			Assert.AreEqual(1, host.Calls);
		}

		[TestMethod]
		[DataRow("h:Length(text, 1 + 1)")]
		[DataRow("f(text, 1 + 1)")]
		[DataRow("h:Length(text, 2)")]
		[DataRow("f(text, 2)")]
		public void ScopedInputWithInteger(string call)
		{
			using var lua = new Lua();
			var host = new Host();
			var run = lua.CreateLambda<Func<Host, OffsetView, ReadOnlySpan<char>, LuaResult>>(
				"view.lua", "return " + call, "h", "f", "text");
			CollectionAssert.AreEqual(new object[] { 5 }, run(host, host.Length, "abc").Values);
			Assert.AreEqual(1, host.Calls);
		}

		[TestMethod]
		[DataRow("h:Length(text, 2147483647 + 1)")]
		[DataRow("f(text, 2147483647 + 1)")]
		public void ScopedInputChecksIntegerRangeBeforeCall(string call)
		{
			using var lua = new Lua();
			var host = new Host();
			var run = lua.CreateLambda<Func<Host, OffsetView, ReadOnlySpan<char>, LuaResult>>(
				"view.lua", "return " + call, "h", "f", "text");
			Assert.ThrowsExactly<OverflowException>(() => run(host, host.Length, "abc"));
			Assert.AreEqual(0, host.Calls);
		}

		[TestMethod]
		public void ScopedInputPreservesTypedOverloadSelection()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, ReadOnlySpan<char>, object, LuaResult>>(
				"view.lua", "return h:LabelView(text, tag), h:LabelView(text, 'tag')", "h", "text", "tag");
			CollectionAssert.AreEqual(new object[] { "object", "string" }, run(new Host(), "abc", "tag").Values);
		}

		[TestMethod]
		public void ScopedInputPreservesTypedTableOverload()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, ReadOnlySpan<char>, LuaTable, LuaResult>>(
				"view.lua", "return h:LabelView(text, tag)", "h", "text", "tag");
			CollectionAssert.AreEqual(new object[] { "object" }, run(new Host(), "abc", new LuaTable()).Values);
		}

		[TestMethod]
		public void VoidContributesNoValue()
			=> Check("local a = h:Single() return a, h:Split()", 2, "one", "a", "b");

		[TestMethod]
		public void OutputsAreSnapshots()
			=> Check("""
				local _, a = h:Find(7)
				local _, b = h:Find(7)
				local t = {[a] = true}
				return a.Number, rawequal(a,b), t[b]
				""", 2, 7, true, true);

		[TestMethod]
		public void ExplicitOutputsAreNotAppended()
			=> Check("""
				local x, y
				local t = table.pack(h:Both(7, ref x, ref y))
				return t.n, t[1], x, y
				""", 1, 1, false, 7, null);

		[TestMethod]
		[DataRow("h:Both(7, ref x)")]
		[DataRow("h:Both(7, text = ref x)")]
		[DataRow("h:Both(7, nil)")]
		[DataRow("h:Middle('abc')")]
		[DataRow("h:Write()")]
		[DataRow("h:Update()")]
		[DataRow("h:View()")]
		[DataRow("h:Create()")]
		[DataRow("h:Tie('a')")]
		[DataRow("h:Ambiguous('a')")]
		public void InvalidOrAmbiguousCallNeverEntersHost(string call)
			=> Check($"local x local ok = pcall(function() {call} end) return ok", 0, false);

		[TestMethod]
		public void ExplicitReferencesBeforeOutputsStillWriteThrough()
			=> Check("local x local s = h:Middle(ref x, 'abc') local y = h:Write(ref x) return x, s, y", 2, 4, "abc", 4);

		[TestMethod]
		public void GenericInferenceAndExplicitSpecialization()
			=> Check("local ok, s = h:Echo('abc') return ok, s, h.Create[clr.int](h)", 2, true, "abc", 0);

		[TestMethod]
		[DataRow("Wide")]
		[DataRow("Optional")]
		[DataRow("Many")]
		public void ApplicableOrdinaryOverloadWins(string method)
			=> Check($"return h:{method}('a')", 1, "normal");

		[TestMethod]
		public void SavedMethodGroupRanksByInputs()
			=> Check("local f = h.Rank return f(h, 'a')", 1, "string");

		[TestMethod]
		public void ExplicitOutputStillAcceptsLuaNumericNarrowing()
			=> Check("""
				local x = 1
				local t = table.pack(h:Select(2, ref x))
				return t[1], x, t.n
				""", 1, "explicit", 2, 1);

		[TestMethod]
		[DataRow("h:Store(ref x)")]
		[DataRow("h:Store(x = ref x)")]
		public void IncompatibleReferenceStorageCannotWin(string call)
			=> Check($"local x : long = 3 local kind, y = {call} return kind, x, y", 1, "long", 4L, 4L);

		[TestMethod]
		public void CompatibleReferenceStorageStillWins()
			=> Check("local x : int = 3 local kind, y = h:Store(ref x) return kind, x, y", 1, "int", 4, null);

		[TestMethod]
		public void ExplicitAliasesKeepTheirStorage()
			=> Check("local n : int = 2 local v = h:Same(ref n, n) return n, v", 1, 3, 3);

		[TestMethod]
		public void BorrowedReceiverReturnsOrdinaryValues()
			=> Check("local c = h.Counter local n, old = c:Next() return c.Value, n, old", 0, 1, 1, 0);

		[TestMethod]
		public void BorrowedReceiverRanksExpandedInputsAtAWarmedSite()
			=> Check("""
				local function run(...)
					local c = h.Counter
					return c:Next(...)
				end
				local a, b = run()
				local c, d = run(3)
				return a, b, c, d, run()
				""", 0, 1, 0, 4, 1, 5, 4);

		[TestMethod]
		public void BorrowedInputIsLiveButOutputIsACopy()
			=> Check("""
				local c = h.Counter
				local copy = h:Advance(ref c)
				c.Value = 3
				return h.Counter.Value, copy.Value
				""", 1, 3, 1);

		[TestMethod]
		public void NullableOutputKeepsOneNilSlot()
			=> Check("return h:Nullable()", 1, (object)null);

		[TestMethod]
		public void ScopedOutputsAreIneligible()
			=> Check("return h:Unsafe('a')", 1, "safe");

		[TestMethod]
		public void WarmedCallsRespectIntegerWidthAndAnnotations()
			=> Check("""
				local function read(n) return h:Number(n) end
				return read(1), read(4294967296), read(2), h:Number(1 : clr.long)
				""", 4, "small", "wide", "small", "wide");

		[TestMethod]
		public void SavedMethodGuardsExpandedArgumentCount()
			=> Check("""
				local f = h.Both
				local function read(...) return f(h, ...) end
				local a = table.pack(read(8))
				local ok = pcall(read, 8, nil)
				local b = table.pack(read(9))
				return a.n, a[2], ok, b.n, b[2]
				""", 2, 3, 8, false, 3, 9);

		[TestMethod]
		public void OrdinaryExceptionDoesNotRetry()
			=> Check("local ok = pcall(function() h:Fail('a') end) return ok", 1, false);

		[TestMethod]
		public void AdaptedExceptionPreservesEarlierWrite()
			=> Check("local x = 1 local ok = pcall(function() h:ThrowAfterWrite(ref x) end) return ok, x", 1, false, 2);
	}
}
