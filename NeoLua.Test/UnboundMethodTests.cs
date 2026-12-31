using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class UnboundMethodTests
	{
		public sealed class Host(string name)
		{
			public int Calls;
			public Host Get() { Calls++; return this; }
			public string Row(string fruit) => name + fruit;
			public bool Same(Host other) => this == other;
			public string Pick(int n) => name + "int";
			public string Pick(string s) => name + "string";
			public string Show<T>(int n) => name + typeof(T).Name + "int";
			public string Show<T>(string s) => name + typeof(T).Name + "string";
			public void Add(ref int n) => n += name.Length;
			public bool TryName(out string result) { result = name; return true; }
			public Func<string, string> Bound => Row;
			[LuaProperty] public string Query<T>() => name;
			public string Query<T, U>(string s) => name + s;
		}

		public interface ILeft { string Take<T>(T value); }
		public interface IRight { string Take<T>(T value); }
		public interface IBoth : ILeft, IRight { }

		public sealed class Shared : IBoth
		{
			public string Take<T>(T value) => typeof(T).Name;
		}

		public sealed class Separate : IBoth
		{
			string ILeft.Take<T>(T value) => "left";
			string IRight.Take<T>(T value) => "right";
		}

		[TestMethod]
		[DataRow("receiver.Take : function(clr.int)")]
		[DataRow("receiver.Take[clr.int] : function(clr.int)")]
		[DataRow("receiver.Take[clr.int]")]
		public void SharedInterfaceMethodsDependOnTheExplicitReceiver(string read)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["shared"] = new Shared();
			env["separate"] = new Separate();
			var result = env.DoChunk($$"""
				local receiver : LuaDLR.Test.UnboundMethodTests.IBoth = separate
				local take = {{read}}
				local function invoke(obj) return take(obj, 1) end
				local first = invoke(shared)
				local ambiguous, reason = pcall(invoke, separate)
				return first, ambiguous, reason, invoke(shared)
				""", "interface.lua");
			Assert.AreEqual("Int32", result[0]);
			Assert.AreEqual(false, result[1]);
			StringAssert.Contains((string)result[2], "ambiguous");
			Assert.AreEqual("Int32", result[3]);
		}

		[TestMethod]
		public void TypedInterfaceCallsResolveTheActualImplementation()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["shared"] = new Shared();
			env["separate"] = new Separate();
			var result = env.DoChunk("""
				local function invoke(obj)
					local c : LuaDLR.Test.UnboundMethodTests.IBoth = obj
					return c:Take(1), c.Take(c, 1), c:Take[clr.int](1)
				end
				local first = invoke(shared)
				local ok, reason = pcall(invoke, separate)
				return first, ok, reason, invoke(shared)
				""", "interface-colon.lua");
			Assert.AreEqual("Int32", result[0]);
			Assert.AreEqual(false, result[1]);
			StringAssert.Contains((string)result[2], "ambiguous");
			CollectionAssert.AreEqual(new object[] { "Int32", "Int32", "Int32" }, result.Values[3..]);
		}

		[TestMethod]
		public void DelegateReceiverChoosesTheSharedInterfaceImplementation()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["separate"] = new Separate();
			env["apply"] = new Func<Func<Shared, int, string>, string>(f => f(new Shared(), 1));
			env["ambiguous"] = new Func<Func<Separate, int, string>, string>(f => f(new Separate(), 1));
			var result = env.DoChunk("""
				local c : LuaDLR.Test.UnboundMethodTests.IBoth = separate
				local take = c.Take[clr.int]
				local ok, reason = pcall(ambiguous, take)
				return ok, reason, apply(take)
				""", "interface-delegate.lua");
			Assert.AreEqual(false, result[0]);
			StringAssert.Contains((string)result[1], "ambiguous");
			Assert.AreEqual("Int32", result[2]);
		}

		private static LuaGlobal Environment(Lua lua)
		{
			var env = lua.CreateEnvironment();
			env["first"] = new Host("A");
			env["other"] = new Host("BB");
			return env;
		}

		[TestMethod]
		public void ReadsEvaluateOnceAndOnlyTheCallerSuppliesSelf()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			var result = env.DoChunk("""
				local row = first:Get().Row
				local function invoke(receiver) return row(receiver, 'Pear') end
				return row, first.Calls, invoke(first), invoke(other), first.Row(other, 'Pear'),
					first:Row('Pear'), first.Bound('Pear'), first.Same(other, other), first:Same(first)
				""", "open.lua");
			Assert.IsNull(((LuaMethod)result[0]).Instance);
			CollectionAssert.AreEqual(new object[] { 1, "APear", "BBPear", "BBPear", "APear", "APear", true, true }, result.Values[1..]);
		}

		[TestMethod]
		public void MissingAndIncompatibleReceiversFailAtTheCallSite()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			var result = env.DoChunk("""
				local f = first.Get
				local function call(x) return pcall(f, x) end
				local empty = pcall(f)
				local wrong = call('a')
				local missing = call(nil)
				local valid = call(other)
				local skipped = pcall(function() return first.Row('Pear') end)
				return empty, wrong, missing, valid, skipped, first.Calls, other.Calls
				""", "self.lua");
			CollectionAssert.AreEqual(new object[] { false, false, false, true, false, 0, 1 }, result.Values);
		}

		[TestMethod]
		public void GenericAndExactSelectionsStayOpen()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			var result = env.DoChunk("""
				local pick = first.Pick
				local show = first.Show[clr.int]
				local exact = show : function(string)
				local add = first.Add : function(ref int)
				local n = 3
				add(other, ref n)
				return pick(other, 1), show(other, 'x'), exact(other, 'z'), n, first.TryName(other)
				""", "select.lua");
			CollectionAssert.AreEqual(new object[] { "BBint", "BBInt32string", "BBInt32string", 5, true, "BB" }, result.Values);
		}

		[TestMethod]
		public void GenericExtensionsUseTheExplicitReceiverAndKeepSignatureSyntax()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			env["items"] = new[] { 1 };
			env["more"] = new[] { 2, 3 };
			var result = env.DoChunk("""
				local firstItem = items.First[clr.int] : function()
				local count = items.Count
				return firstItem(more), count(more), items.First(more)
				""", "extensions.lua");
			CollectionAssert.AreEqual(new object[] { 2, 2, 2 }, result.Values);
		}

		[TestMethod]
		public void OnlyASelectedGenericPropertyUsesTheLookupObject()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			var result = env.DoChunk("""
				local name = first.Query[clr.string]
				local query = first.Query[clr.int, clr.string]
				return name, query(other, 'Pear'), query
				""", "property.lua");
			Assert.AreEqual("A", result[0]);
			Assert.AreEqual("BBPear", result[1]);
			Assert.IsNull(((LuaMethod)result[2]).Instance);
		}

		[TestMethod]
		public void ExpandedArgumentsCanSupplySelf()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			var result = env.DoChunk("""
				local pick = first.Pick
				local function invoke(...) return pick(...) end
				local function args() return other, 'fruit' end
				return invoke(first, 1), invoke(args()), invoke(other, 2)
				""", "expand.lua");
			CollectionAssert.AreEqual(new object[] { "Aint", "BBstring", "BBint" }, result.Values);
		}

		[TestMethod]
		public void CachedRulesDistinguishBoundAndOpenMethods()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			env["bound"] = new LuaMethod(env["first"], typeof(Host).GetMethod(nameof(Host.Same)));
			var result = env.DoChunk("""
				local function test(f) return f(other, other) end
				return test(first.Same), test(bound), test(first.Same)
				""", "cache.lua");
			CollectionAssert.AreEqual(new object[] { true, false, true }, result.Values);
		}

		[TestMethod]
		public void DelegateConversionsRequireAnExplicitReceiver()
		{
			using var lua = new Lua();
			var env = Environment(lua);
			env["apply"] = new Func<Func<Host, string, string>, string>(f => f((Host)env["other"], "Pear"));
			var result = env.DoChunk("""
				local open = first.Row.Delegate
				return first.Row, apply(first.Row), apply(first.Pick), open(other, 'Pear')
				""", "delegate.lua");
			var row = (Func<Host, string, string>)((LuaMethod)result[0]).Delegate;
			Assert.IsNull(row.Target);
			Assert.AreEqual("BBPear", row((Host)env["other"], "Pear"));
			Assert.AreEqual("BBPear", result[1]);
			Assert.AreEqual("BBstring", result[2]);
			Assert.AreEqual("BBPear", result[3]);
		}
	}
}
