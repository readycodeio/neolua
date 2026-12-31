using System;
using System.Collections.Generic;
using System.Linq.Expressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class SnapshotArgumentTests
	{
		public struct Counter { public int Value; }
		public struct Comparable : IComparable<Comparable>
		{
			public int CompareTo(Comparable other) => 0;
		}

		public sealed class Host
		{
			public int Calls;
			public object Field;
			public object[] Slots = new object[1];
			public object Property { set => Echo(value); }
			public Counter Position => new Counter { Value = 6 };
			public object this[object index] { get => Echo(index); set => Echo(value); }

			public object Echo(object value) { Calls++; return value; }
			public object ClassOnly(object value) => Echo(value);
			public object ClassOnly<T>(T value) where T : class => Echo(value);
			public object Disposable(object value) => Echo(value);
			public object Disposable<T>(T value) where T : struct, IDisposable => Echo(value);
			public void Collect(params object[] values) => Calls++;
			public void Tail(int first, params object[] values) => Calls++;
			public void Common<T>(T a, T b) => Calls++;
			public object Choose<T>(T value) where T : IComparable<T> => "comparable";
			public object Choose(object value) => Echo(value);
			public string Pack(params object[] values) => "params";
			public string Pack(Counter value) => "typed";
			public string Optional<T>(T value, int count = 3) => $"{typeof(T).Name}:{count}";
			public string Mixed<T>(int count, T value) => $"{typeof(T).Name}:{count}";
			public string Multiple<T>(params T[] values) => $"{typeof(T).Name}:{values.Length}";
			public string TypedPack(params object[] values) => "params";
			public string TypedPack(params Counter[] values) => "typed";
			public string Select(object value) { Calls++; return "object"; }
			public string Select(Counter value) => value.Value == 6 ? "typed" : "missing";
			public string Generic(object value) { Calls++; return "object"; }
			public string Generic<T>(T value) => typeof(T).Name;
			public string Infer(object value) { Calls++; return "object"; }
			public string Infer<T>(T value) where T : struct => typeof(T).Name;
		}

		[TestMethod]
		[DataRow("host:Echo(c)")]
		[DataRow("host:ClassOnly(c)")]
		[DataRow("host:Disposable(c)")]
		[DataRow("host:Choose(c)")]
		[DataRow("local f = host.Choose; f(host, c)")]
		[DataRow("host:Echo(value=c)")]
		[DataRow("local echo = host.Echo; echo(host, c)")]
		[DataRow("callback(c)")]
		[DataRow("typedCallback(c)")]
		[DataRow("host:Common(1, c)")]
		[DataRow("host:Common(clr.System.Object(), c)")]
		[DataRow("host:Collect(1, c)")]
		[DataRow("host:Collect(pair())")]
		[DataRow("host:Collect(0, pair())")]
		[DataRow("host:Tail(pair())")]
		[DataRow("host.Field = c")]
		[DataRow("host.Property = c")]
		[DataRow("host.Slots[0] = c")]
		[DataRow("host[1] = c")]
		[DataRow("local x = host[c]")]
		[DataRow("host[c] = 1")]
		[DataRow("typed:Echo(typed.Position)")]
		[DataRow("typed:Collect(typed.Position)")]
		[DataRow("typed.Field = typed.Position")]
		[DataRow("typed.Property = typed.Position")]
		[DataRow("typed[0] = typed.Position")]
		[DataRow("local x = typed[typed.Position]")]
		public void ObjectConversionFailsBeforeCallingTheHost(string operation)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			var snapshot = LuaStruct.Box(host.Position);
			Func<object, object> callback = host.Echo;
			env["host"] = host;
			env["c"] = snapshot;
			env["callback"] = callback;
			env["pair"] = new Func<LuaResult>(() => new LuaResult(1, snapshot));

			var result = env.DoChunk($"return pcall(function() {operation} end)", "guard.lua",
				new KeyValuePair<string, object>("typed", host),
				new KeyValuePair<string, object>("typedCallback", callback));

			Assert.AreEqual(0, host.Calls);
			Assert.IsNull(host.Field);
			Assert.IsNull(host.Slots[0]);
			Assert.AreEqual(false, result[0]);
			Assert.IsInstanceOfType<string>(result[1]);
			// Without an object bound, inference fails before the clone guard.
			if (operation == "host:Common(1, c)")
			{
				StringAssert.Contains((string)result[1], "Common");
				return;
			}
			StringAssert.Contains((string)result[1], "Counter");
			StringAssert.Contains((string)result[1], "clone");
		}

		[TestMethod]
		public void CloningCannotSupplyAMissingGenericBound()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["c"] = LuaStruct.Box(host.Position);

			// Neither int nor Counter can absorb the other. Cloning changes
			// mutability, but it does not introduce an object bound for T.
			var result = env.DoChunk("""
				local copy = clone(c)
				return pcall(function() host:Common(1, copy) end)
				""", "inference.lua");
			Assert.AreEqual(0, host.Calls);
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "Common");
		}

		[TestMethod]
		[DataRow(true)]
		[DataRow(false)]
		public void CachedObjectCallChecksEachArgument(bool snapshotFirst)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			object box = host.Position;
			object snapshot = LuaStruct.Box(host.Position);
			env["host"] = host;
			env["first"] = snapshotFirst ? snapshot : box;
			env["second"] = snapshotFirst ? box : snapshot;

			var result = env.DoChunk("""
				local function call(x) return host:Echo(x) end
				local a, b = pcall(call, first)
				local c, d = pcall(call, second)
				return a, b, c, d
				""", "cache.lua");

			Assert.AreEqual(1, host.Calls);
			Assert.AreEqual(!snapshotFirst, result[0]);
			Assert.AreEqual(snapshotFirst, result[2]);
			Assert.AreSame(box, result[snapshotFirst ? 3 : 1]);
		}

		[TestMethod]
		[DataRow("host:Infer(c)")]
		[DataRow("infer(host, c)")]
		[DataRow("host:Generic(c)")]
		[DataRow("generic(host, c)")]
		public void StructInferenceWinsOverObject(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["c"] = LuaStruct.Box(host.Position);

			var result = env.DoChunk($"local infer, generic = host.Infer, host.Generic; return {call}", "infer.lua");

			Assert.AreEqual("Counter", result[0]);
			Assert.AreEqual(0, host.Calls);
		}

		[TestMethod]
		[DataRow("host:Pack(x)", "typed")]
		[DataRow("host:TypedPack(x)", "typed")]
		[DataRow("host:Multiple(values=array)", "Counter:2")]
		[DataRow("host:Select(...)", "typed")]
		[DataRow("host:Optional(...)", "Counter:3")]
		[DataRow("pack(host, x)", "typed")]
		[DataRow("host:Optional(x)", "Counter:3")]
		[DataRow("optional(host, x)", "Counter:3")]
		[DataRow("host:Optional(value=x)", "Counter:3")]
		[DataRow("host:Optional(count=4, value=x)", "Counter:4")]
		[DataRow("host:Mixed(value=x, count=4)", "Counter:4")]
		[DataRow("host:Mixed(4, value=x)", "Counter:4")]
		[DataRow("host:Multiple(x, x)", "Counter:2")]
		[DataRow("host:Select(get())", "typed")]
		[DataRow("select(host, get())", "typed")]
		[DataRow("host:Generic(get())", "Counter")]
		[DataRow("generic(host, get())", "Counter")]
		[DataRow("host:Optional(get())", "Counter:3")]
		[DataRow("optional(host, get())", "Counter:3")]
		public void ResolveSuppliedValuesBeforeBinding(string call, string expected)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["c"] = LuaStruct.Box(host.Position);
			env["box"] = host.Position;
			env["array"] = new[] { host.Position, host.Position };

			var result = env.DoChunk($$"""
				local pack, select, generic, optional = host.Pack, host.Select, host.Generic, host.Optional
				local function run(x, ...)
					local function get() return x end
					return {{call}}
				end
				return run(box, box), run(c, c)
				""", "resolve.lua");

			Assert.AreEqual(expected, result[0]);
			Assert.AreEqual(expected, result[1]);
		}

		[TestMethod]
		public void ConstrainedGenericFallsBackToObjectForIncompatibleWritableStructs()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			object box = host.Position;
			env["host"] = host;
			env["box"] = box;

			env["comparable"] = LuaStruct.Box(new Comparable());
			var result = env.DoChunk("return host:Choose(box), host:Choose(comparable)", "constraint.lua");

			Assert.AreSame(box, result[0]);
			Assert.AreEqual("comparable", result[1]);
			Assert.AreEqual(1, host.Calls);
		}

		[TestMethod]
		public void CachedRulesCheckEachReturnedValueAndTheResultCount()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["c"] = LuaStruct.Box(host.Position);
			var result = env.DoChunk("""
				local function apply(...)
					local function get(...) return ... end
					return host:Optional(get(...))
				end
				return apply(1), apply(c), apply(c, 4), apply(1, 5)
				""", "expand.lua");

			CollectionAssert.AreEqual(new[] { "Int32:3", "Counter:3", "Counter:4", "Int32:5" }, result.Values);
		}

		[TestMethod]
		public void OnlyClosedObjectParametersRequireCloning()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			var snapshot = LuaStruct.Box(host.Position);
			env["host"] = host;
			env["c"] = snapshot;

			var result = env.DoChunk("""
				local function pass(x, ...) return x, ... end
				local function typed(x) : object return x end
				local t = {}
				rawset(t, c, typed(c))
				local ok, a, b = pcall(pass, rawget(t, c), c)
				assert(ok and rawequal(a, b))
				local select = host.Select
				return a, b, host:Select(a), select(host, b), host:Generic(a), host:Echo(clone(b))
				""", "transport.lua");

			Assert.AreSame(snapshot, result[0]);
			Assert.AreSame(snapshot, result[1]);
			Assert.AreEqual("typed", result[2]);
			Assert.AreEqual("typed", result[3]);
			Assert.AreEqual("Counter", result[4]);
			Assert.AreNotSame(snapshot, result[5]);
			Assert.AreEqual(1, host.Calls);
		}

		[TestMethod]
		public void LuaFunctionsAndHostDelegatesCanShareASignatureAndCallSite()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			var snapshot = LuaStruct.Box(host.Position);
			env["c"] = snapshot;
			Expression<Func<object, LuaResult>> hostFunction = x => new LuaResult(host.Echo(x));
			env["hostFunction"] = hostFunction.Compile();

			var result = env.DoChunk("""
				local function pass(x) return x end
				local function call(f) return f(c) end
				local a, b = pcall(call, pass)
				local d, e = pcall(call, hostFunction)
				local g, h = pcall(call, pass)
				return a, b, d, e, g, h
				""", "delegate.lua");

			Assert.AreEqual(0, host.Calls);
			Assert.AreEqual(true, result[0]);
			Assert.AreSame(snapshot, result[1]);
			Assert.AreEqual(false, result[2]);
			StringAssert.Contains((string)result[3], "clone");
			Assert.AreEqual(true, result[4]);
			Assert.AreSame(snapshot, result[5]);
		}
	}
}
