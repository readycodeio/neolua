using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class AssignmentDeconstructionTests : TestHelper
	{
		public sealed class Host
		{
			public int Calls { get; private set; }

			public (int, string) Pair()
			{
				Calls++;
				return (7, "seven");
			}

			public object[] Values { get; } = { 1, 2 };
			public object AsObject() => Values;
			public object[] AsArray() => Values;

			public DeconstructionTests.Counter Counter() => new();
		}

		[TestMethod]
		[DataRow("local x, y = host:Pair()")]
		[DataRow("local pair = host:Pair() local x, y = pair")]
		[DataRow("local x, y x, y = host:Pair()")]
		[DataRow("local function forward() return host:Pair() end local x, y = forward()")]
		[DataRow("local function take(...) local x, y = ... return x, y end local x, y = take(host:Pair())")]
		public void SinglePairFillsTwoTargetsOnce(string setup)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk(setup + " return x, y, host.Calls", "pair.lua"), 7, "seven", 1);
		}

		[TestMethod]
		public void TypedCallFillsRemainingTypedLocals()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<Func<Host, LuaResult>>("typed.lua", """
				local tag, x : int, y : string = 'ok', host:Pair()
				return tag, x, y, host.Calls
				""", "host");
			TestResult(run(new Host()), "ok", 7, "seven", 1);
		}

		[TestMethod]
		public void ReferenceTupleWithNilFirstComponentFillsTableTargets()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["pair"] = Tuple.Create<string, int>(null, 42);
			TestResult(env.DoChunk("""
				local t = { x = 1 }
				t.tag, t.x, t[2] = 'ok', pair
				return t.tag, t.x, t[2]
				""", "table.lua"), "ok", null, 42);
		}

		[TestMethod]
		[DataRow("host:AsObject()")]
		[DataRow("host:AsArray()")]
		public void ArrayFromTypedOrDynamicCallIsOneValue(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["dynamic"] = host;
			var code = lua.CompileChunk($$"""
				local a, b = {{call}}
				local host = dynamic
				local tag, c, d = 'ok', {{call}}
				return a, b, tag, c, d
				""", "array.lua", null, new System.Collections.Generic.KeyValuePair<string, Type>("host", typeof(Host)));
			TestResult(code.Run(env, host), host.Values, null, "ok", host.Values, null);
		}

		[TestMethod]
		[DataRow("host:AsObject()")]
		[DataRow("host:AsArray()")]
		[DataRow("host.Values")]
		public void ArrayKeepsIdentityAcrossLuaForwarding(string expression)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk($$"""
				local function forward() return {{expression}} end
				local a, b = forward()
				local c = {{expression}}
				return a, b, c, forward()
				""", "forward.lua");
			TestResult(result, host.Values, null, host.Values, host.Values);
			Assert.AreSame(host.Values, env.DoChunk($"return {expression}", "single.lua")[0]);
		}

		[TestMethod]
		[DataRow("pcall(get)")]
		[DataRow("coroutine.resume(coroutine.create(get))")]
		public void ClrDelegateSuppliesOneArrayAcrossProtectedCalls(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["get"] = new Func<object[]>(host.AsArray);
			var result = env.DoChunk($"local ok, a, b = {call} return ok, a, b", "delegate.lua");
			TestResult(result, true, host.Values, null);
		}

		[TestMethod]
		public void EnumeratorReturningAnArrayHasOneCurrentValue()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			var iterator = Lua.GetEnumIteratorResult(new[] { host.Values }.GetEnumerator());
			env["iter"] = iterator[0];
			env["state"] = iterator[1];
			TestResult(env.DoChunk("return iter(state, nil)", "iter.lua"), (object)host.Values);
		}

		public sealed class Entry
		{
			internal void Deconstruct(out int x, out int y) => (x, y) = (4, 5);
		}

		[TestMethod]
		public void MissingOrInaccessibleMethodKeepsTheOriginalValue()
		{
			using var lua = new Lua();
			var script = lua.CompileChunk("local x, y = entry return x, y", "access.lua", null);
			var guest = lua.CreateEnvironment();
			var owner = lua.CreateEnvironment(typeof(Entry).Assembly);
			var entry = new Entry();
			guest["entry"] = owner["entry"] = entry;
			TestResult(script.Run(guest), entry, null);
			TestResult(script.Run(owner), 4, 5);
			TestResult(script.Run(guest), entry, null);
		}

		public sealed class External { }

		public static void Deconstruct(External value, out int x, out int y) => (x, y) = (8, 9);

		[TestMethod]
		public void NewExtensionReplacesAScalarFallback()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var value = new External();
			env["item"] = value;
			var script = lua.CompileChunk("local x, y = item return x, y", "extension.lua", null);
			TestResult(script.Run(env), value, null);
			LuaType.RegisterMethodExtension(typeof(External), typeof(AssignmentDeconstructionTests), "Deconstruct");
			TestResult(script.Run(env), 8, 9);
		}

		[TestMethod]
		public void LoadedFunctionAdjustsScalarsAndPairs()
		{
			using var lua = new Lua(new byte[32]);
			var env = lua.CreateEnvironment();
			env["point"] = new Point(1, 2);
			TestResult(env.DoChunk("""
				local f = assert(load(string.dump(function(value) local x, y = value return x, y end)))
				local a, b = f(3)
				return a, b, f(point)
				""", "dump.lua"), 3, null, 1, 2);
		}

		public sealed record Point(int X, int Y);

		[TestMethod]
		[DataRow("tuple")]
		[DataRow("point")]
		[DataRow("ambiguous")]
		public void InvalidDeconstructionFailsBeforeAnyStore(string source)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["tuple"] = (1, 2, 3);
			env["point"] = new Point(1, 2);
			env["ambiguous"] = new DeconstructionTests.Ambiguous();
			var targets = source == "point" ? "tag, x, y, z" : "tag, x, y";
			var result = env.DoChunk($$"""
				local tag, x, y, z = 'old', 4, 5, 6
				local ok, err = pcall(function() {{targets}} = 'new', {{source}} end)
				return ok, tag, x, y, z, err
				""", "failure.lua");
			Assert.AreEqual(6, result.Count);
			Assert.AreEqual(false, result[0]);
			Assert.AreEqual("old", result[1]);
			Assert.AreEqual(4, result[2]);
			Assert.AreEqual(5, result[3]);
			Assert.AreEqual(6, result[4]);
			StringAssert.Contains(((string)result[5]).ToLowerInvariant(), source == "ambiguous" ? "ambiguous" : "deconstruct");
		}

		[TestMethod]
		public void MutableReceiverNeedsAnExistingBox()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			object boxed = new DeconstructionTests.Counter();
			env["boxed"] = boxed;
			TestResult(env.DoChunk("""
				local ok = pcall(function() local a, b = host:Counter() end)
				local x, y = boxed
				return ok, x, y
				""", "receiver.lua"), false, 1, 2);
			Assert.AreEqual(1, ((DeconstructionTests.Counter)boxed).Value);
		}

		[TestMethod]
		public void TupleComponentsPreserveSnapshotsAndBoxIdentity()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object boxed = new DeconstructionTests.Counter();
			env["pair"] = (new DeconstructionTests.Counter(), boxed);
			TestResult(env.DoChunk("""
				local x, y = pair
				local ok = pcall(function() x.Value = 4 end)
				y.Value = 5
				return ok, x.Value, y.Value
				""", "components.lua"), false, 0, 5);
			Assert.AreEqual(5, ((DeconstructionTests.Counter)boxed).Value);
		}

		[TestMethod]
		public void MultipleResultsIncludingNilAndEmptyResultsKeepLuaAdjustment()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var point = new Point(1, 2);
			env["point"] = point;
			TestResult(env.DoChunk("""
				local function many() return point, nil end
				local function none() end
				local a, b, c = many()
				local d, e = none()
				local f, g = nil
				local h, i = 42
				return a, b, c, d, e, f, g, h, i
				""", "results.lua"), point, null, null, null, null, null, null, 42, null);
		}

		[TestMethod]
		public void NonFinalExpressionsAndSingleTargetsKeepTheWholeValue()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var point = new Point(1, 2);
			env["point"] = point;
			TestResult(env.DoChunk("""
				local function forward() return point end
				local value = forward()
				local a, b, c = point, 0, forward()
				local t = {forward()}
				return a, b, c, value, #t, t[1], select('#', forward()), forward()
				""", "single.lua"), point, 0, point, point, 1, point, 1, point);
		}
	}
}
