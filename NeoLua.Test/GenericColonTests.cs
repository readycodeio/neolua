using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class GenericColonTests
	{
		public sealed class Host
		{
			public string Echo<T>(T value) => typeof(T).Name + ":" + value;
			public int Read<T>(ref T value, out T copy) { copy = value; return 42; }
			public static int Static<T>(object value) => 1;
			public string Name() => "host";
			public Func<T, T> Factory<T>() => value => value;
			public int Length(int[] values) => values.Length;
			public int Pick<T>(int value) => value;
			public int Pick<T>(long value) => -1;
		}

		[TestMethod]
		public void EvaluateReceiverOnceBeforeSpecializationAndArguments()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local trace = ""
				local function mark(s, value) trace = trace .. s return value end
				local result = mark("r", host):Echo[mark("t", clr.int)](mark("a", 9))
				return result, trace
				""", "order.lua");
			CollectionAssert.AreEqual(new object[] { "Int32:9", "rta" }, result.Values);
		}

		[TestMethod]
		public void GenericColonCallInsideAnArgumentPreservesAnnotations()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("""
				local function echo(x) return x end
				return echo(host:Echo[clr.int](7 : clr.int)), host:Echo[clr.string] "x"
				""", "nested.lua");
			CollectionAssert.AreEqual(new object[] { "Int32:7", "String:x" }, result.Values);
		}

		[TestMethod]
		public void OnlyTheGenericMethodReceivesSelfWhenCallingItsResult()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("return host:Factory[clr.int]()(7)", "factory.lua");
			Assert.AreEqual(7, result[0]);
		}

		[TestMethod]
		public void GenericColonCallCanSupplyRefAndOmitOut()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("local v = 7 return host:Read[clr.int](ref v)", "ref.lua");
			CollectionAssert.AreEqual(new object[] { 42, 7 }, result.Values);
		}

		[TestMethod]
		public void CannotUseColonToCallAStaticGenericMethod()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["kind"] = LuaType.GetType(typeof(Host));
			var result = env.DoChunk("return pcall(function() return kind:Static[clr.int]() end)", "static.lua");
			Assert.AreEqual(false, result[0]);
		}

		[TestMethod]
		public void BareGenericColonReadStillFailsToCompile()
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk("return host:Echo[clr.int]", "bare.lua", null));
		}

		[TestMethod]
		public void ArrayAnnotationsAndNestedSpecializationsAreDistinct()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			env["numbers"] = new[] { 1, 2 };
			var result = env.DoChunk("""
				local h : LuaDLR.Test.GenericColonTests.Host = host
				local function echo(x) return x end
				h:Echo[clr.int](1)
				return echo(h:Pick[clr.System.Collections.Generic.List[clr.int]](value = 7 : clr.int)),
				       h:Length(numbers : int[])
				""", "brackets.lua");
			CollectionAssert.AreEqual(new object[] { 7, 2 }, result.Values);
		}

		[TestMethod]
		public void ClrCanCreateAnOpenDelegateFromAnInstanceMethod()
		{
			var method = new LuaMethod(null, typeof(Host).GetMethod(nameof(Host.Name)));
			var open = (Func<Host, string>)method.Delegate;
			Assert.IsNull(open.Target);
			Assert.AreEqual("host", open(new Host()));
		}
	}
}
