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
			public string Select(object value) { Calls++; return "object"; }
			public string Select(Counter value) => "typed";
			public string Generic(object value) { Calls++; return "object"; }
			public string Generic<T>(T value) => typeof(T).Name;
			public string Infer(object value) { Calls++; return "object"; }
			public string Infer<T>(T value) where T : struct => typeof(T).Name;
		}

		[TestMethod]
		[DataRow("host:Echo(c)")]
		[DataRow("host:ClassOnly(c)")]
		[DataRow("host:Disposable(c)")]
		[DataRow("host:Echo(value=c)")]
		[DataRow("local echo = host.Echo; echo(c)")]
		[DataRow("callback(c)")]
		[DataRow("typedCallback(c)")]
		[DataRow("host:Common(1, c)")]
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
			StringAssert.Contains((string)result[1], "Counter");
			StringAssert.Contains((string)result[1], "clone");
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
		[DataRow("infer(c)")]
		[DataRow("host:Generic(c)")]
		[DataRow("generic(c)")]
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
				return a, b, host:Select(a), select(b), host:Generic(a), host:Echo(clone(b))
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
