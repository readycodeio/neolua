using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class BoxedArgumentTests
	{
		public struct Counter
		{
			public int Value;
		}

		public sealed class Host
		{
			public object Received { get; set; }
			public object[] Arguments { get; private set; }

			public object Echo(object value) => Received = value;
			public int IncrementCopy(Counter value) => ++value.Value;
			public void Collect(params object[] arguments) => Arguments = arguments;
		}

		[TestMethod]
		[DataRow("return host:Echo(c)")]
		[DataRow("local echo = host.Echo; return echo(host, c)")]
		[DataRow("return callback(c)")]
		[DataRow("local ok, x = pcall(host.Echo, host, c); assert(ok); return x")]
		[DataRow("host.Received = c; return host.Received")]
		public void ObjectArgumentsRetainTheHostBox(string script)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			object box = new Counter { Value = 6 };
			env["host"] = host;
			env["c"] = box;
			env["callback"] = new Func<object, object>(host.Echo);

			var result = env.DoChunk(script, "argument.lua");

			Assert.IsTrue(ReferenceEquals(box, host.Received));
			Assert.IsTrue(ReferenceEquals(box, result[0]));
		}

		[TestMethod]
		public void MixedArgumentsRetainIdentityAndTypedParametersTakeACopy()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			object first = new Counter { Value = 6 };
			object second = new Counter { Value = 8 };
			env["host"] = new Host();
			env["a"] = first;
			env["b"] = second;

			var result = env.DoChunk("""
				local function echo(x) return host:Echo(x) end
				local x = echo(a)
				local n, s, flag, empty = echo(2 + 3), echo("hi"), echo(false), echo(nil)
				local y = echo(b)
				local changed = host:IncrementCopy(y)
				x.Value = 7
				return n, s, flag, empty, changed, x, y
				""", "mixed.lua");

			Assert.AreEqual(5, result[0]);
			Assert.AreEqual("hi", result[1]);
			Assert.AreEqual(false, result[2]);
			Assert.IsNull(result[3]);
			Assert.AreEqual(9, result[4]);
			Assert.AreEqual(8, ((Counter)second).Value);
			Assert.IsTrue(ReferenceEquals(first, result[5]));
			Assert.IsTrue(ReferenceEquals(second, result[6]));
			Assert.AreEqual(7, ((Counter)first).Value);
		}

		[TestMethod]
		[DataRow("host:Collect(c, c, c, 9)")]
		[DataRow("host:Collect(c, pair(), pair())")]
		[DataRow("host:Collect(c, (pair()), pair())")]
		[DataRow("local function f(...) host:Collect(c, (...), ...) end; f(c, 9)")]
		public void ParamsPreservesBoxesAndAdjustsOnlyTheFinalListToMultipleValues(string script)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			object box = new Counter { Value = 6 };
			env["host"] = host;
			env["c"] = box;
			env["pair"] = new Func<LuaResult>(() => new LuaResult(box, 9));

			env.DoChunk(script, "params.lua");

			Assert.AreEqual(4, host.Arguments.Length);
			Assert.AreEqual(9, host.Arguments[3]);
			Assert.IsTrue(ReferenceEquals(box, host.Arguments[0]));
			Assert.IsTrue(ReferenceEquals(box, host.Arguments[1]));
			Assert.IsTrue(ReferenceEquals(box, host.Arguments[2]));
		}
	}
}
