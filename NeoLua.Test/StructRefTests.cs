using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class StructRefTests
	{
		public struct Point(int x)
		{
			public int X = x;
		}

		public delegate void Change(ref Point p);
		public delegate int ReadAfterWrite(ref int x, in int y);

		public sealed class Host
		{
			public int Calls;
			public int Increment(ref int x, in int y) => IncrementStatic(ref x, in y);
			public static int IncrementStatic(ref int x, in int y)
			{
				x++;
				return y;
			}

			public string Append(ref readonly string input, ref string text)
			{
				text += "!";
				return input;
			}

			public long Copy(ref int x, in long y, int z)
			{
				x++;
				return y + z;
			}

			public Point Position => new Point(2);
			public void Add(ref Point p) { Calls++; p.X++; }
			public void InOut([In, Out] ref Point p) => Add(ref p);
			public void Optional([Optional] ref Point p) => Add(ref p);
			public void NullableValue(ref Point? p) => Calls++;
			public void Pair(ref Point first, ref Point second) => Calls++;
			public void Value(object input) => Calls++;
			public void Pack(params object[] inputs) => Calls++;
			public void Read(in Point input) => Calls++;
			public void Assign(out int output, out Point p)
			{
				Calls++;
				p = Position;
				output = p.X;
			}

			public LuaResult Results(ref Point p)
			{
				Add(ref p);
				return new LuaResult(p.X, null);
			}

			public int Observe(in Point first, ref Point p, ref readonly Point last)
			{
				p.X++;
				return first.X * 10 + last.X;
			}

			public int Replace(ref Point p, ref Point alias)
			{
				Calls++;
				p = new Point(17);
				return ++alias.X;
			}

			public void Fail(ref Point p)
			{
				p.X = 11;
				throw new InvalidOperationException("after edit");
			}

			public int Mixed(ref Point edit, in Point input, out Point result, ref readonly Point last)
			{
				Calls++;
				edit.X += input.X;
				result = new Point(last.X + edit.X);
				return edit.X;
			}
		}

		private const string Typed = "local h : LuaDLR.Test.StructRefTests.Host = host ";
		private const string Dynamic = "local h = host ";

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void SameLocalAliasesButEqualNumbersDoNotShareStorage(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local x = 1
				local copy = x
				local first = h:Increment(ref x, copy)
				local second = h:Increment(ref x, x)
				copy = x
				local third = h:Increment(ref x, copy)
				return first, second, third, x, copy
				""", "alias-sites.lua");
			CollectionAssert.AreEqual(new object[] { 1, 3, 3, 4, 3 }, result.Values);
		}

		[TestMethod]
		[DataRow("local h = host; return h:Increment(y = x, x = ref x)")]
		[DataRow("local increment = host.Increment; return increment(host, ref x, x)")]
		[DataRow("local H <const> = clr.LuaDLR.Test.StructRefTests.Host; return H.IncrementStatic(ref x, x)")]
		[DataRow("return increment(ref x, x)")]
		public void ReadonlyInputSharesTypedLocalAcrossCallForms(string call)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			env["increment"] = (ReadAfterWrite)host.Increment;
			var result = env.DoChunk("local x : int = 1; " + call, "alias-form.lua");
			CollectionAssert.AreEqual(new object[] { 2 }, result.Values);
		}

		[TestMethod]
		public void EarlierReadonlyStringInputSeesReplacementInTheSameLocal()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("local s = 'Hello' return host:Append(s, ref s), s", "alias-string.lua");
			Assert.AreEqual("Hello!", result[1]);
			Assert.AreEqual("Hello!", result[0]);
			Assert.AreEqual(2, result.Count);
		}

		[TestMethod]
		public void ByValueAndConvertedReadonlyInputsKeepTheirOriginalValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("local x = 1 return host:Copy(ref x, x, x), x", "alias-convert.lua");
			CollectionAssert.AreEqual(new object[] { 2L, 2 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void BothArgumentsAliasDuringWholeValueReplacement(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local edit = clone(h.Position)
				local alias : LuaDLR.Test.StructRefTests.Point = edit
				local n = h:Replace(ref edit, ref alias)
				return n, edit.X, alias.X, h.Position.X
				""", "alias.lua");
			CollectionAssert.AreEqual(new object[] { 18, 18, 18, 2 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void RejectedValuesDoNotReachHostAtSharedSite(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			object writable = new Point(3);
			env["writable"] = writable;
			var result = env.DoChunk(declaration + """
				local function add(p) h:Add(ref p) end
				local immutable = h.Position
				local a = pcall(add, immutable)
				local b = pcall(add, writable)
				local c = pcall(add, immutable)
				local d = pcall(add, clone(immutable))
				local e = pcall(function() h:Add(ref h.Position) end)
				return a,b,c,d,e,immutable.X
				""", "cached.lua");
			CollectionAssert.AreEqual(new object[] { false, true, false, true, false, 2 }, result.Values);
			Assert.AreEqual(2, host.Calls);
			Assert.AreEqual(4, ((Point)writable).X);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void EditsSurviveHostException(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local p = clone(h.Position)
				local ok = pcall(function() h:Fail(ref p) end)
				return ok, p.X
				""", "exception.lua");
			CollectionAssert.AreEqual(new object[] { false, 11 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void MixedArgumentsProduceOnlyTheMethodResult(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local edit = clone(h.Position)
				local output
				local function capture(...) return select('#', ...), ... end
				local count, n = capture(h:Mixed(ref edit, h.Position, ref output, h.Position))
				return n, edit.X, output.X, count
				""", "mixed.lua");
			CollectionAssert.AreEqual(new object[] { 4, 4, 6, 1 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void ReadonlyInputsSeeTheWritableAliasDuringTheCall(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local p = clone(h.Position)
				local alias : LuaDLR.Test.StructRefTests.Point = p
				return h:Observe(last = alias, p = ref p, first = p)
				""", "observe.lua");
			CollectionAssert.AreEqual(new object[] { 33 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void NamedArgumentsRunOnceInSourceOrder(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + """
				local p = clone(h.Position)
				local order = ""
				local function next(name)
					order = order .. name
					return p
				end
				local n = h:Observe(last = next("a"), p = ref next("b"), first = next("c"))
				return order, n, p.X
				""", "order.lua");
			CollectionAssert.AreEqual(new object[] { "abc", 33, 3 }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void ForwardedResultsPreserveTrailingNil(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk(declaration + "return h:Results(ref clone(h.Position))", "results.lua");
			CollectionAssert.AreEqual(new object[] { 3, null }, result.Values);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void ExpandedArgumentsCannotSupplyReferences(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk(declaration + """
				local p = clone(h.Position)
				local function pair() return p, p end
				local ok, err = pcall(function() h:Replace(pair()) end)
				return ok, type(err), p.X
				""", "expanded.lua");
			CollectionAssert.AreEqual(new object[] { false, "string", 2 }, result.Values);
			Assert.AreEqual(0, host.Calls);
		}

		[TestMethod]
		[DataRow("h:Add(nil)")]
		[DataRow("h:Add()")]
		[DataRow("h:Optional()")]
		[DataRow("h:Add('wrong')")]
		[DataRow("h:Add(clone(h.Position))")]
		[DataRow("local p = 'wrong' h:Add(ref p)")]
		[DataRow("h:NullableValue(ref clone(h.Position))")]
		[DataRow("h:Pair(ref clone(h.Position), ref h.Position)")]
		[DataRow("local p = clone(h.Position) h:Pair(ref p, p)")]
		[DataRow("local p = clone(h.Position) h:Pair(p, ref p)")]
		[DataRow("local p = clone(h.Position) h:Mixed(ref p, p)")]
		[DataRow("local p = clone(h.Position) h:Mixed(ref p, p, p, p)")]
		[DataRow("local p = clone(h.Position) h:Read(ref p)")]
		[DataRow("local p = clone(h.Position) h:Value(ref p)")]
		[DataRow("local p = clone(h.Position) h:Value(p, ref p)")]
		[DataRow("local p = clone(h.Position) h:Value(p, unknown = ref p)")]
		[DataRow("local p = clone(h.Position) h:Pack(p, ref p)")]
		[DataRow("local p = clone(h.Position) local f = function(x) h:Value(1) end f(ref p)")]
		public void InvalidStorageFailsBeforeAnyHostCall(string body)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk($"local h = host local ok, err = pcall(function() {body} end) return ok, type(err)", "reject.lua");
			CollectionAssert.AreEqual(new object[] { false, "string" }, result.Values);
			Assert.AreEqual(0, host.Calls);
		}

		[TestMethod]
		[DataRow(Typed)]
		[DataRow(Dynamic)]
		public void LaterInvalidArgumentLeavesEarlierDestinationUnchanged(string declaration)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["host"] = host;
			var result = env.DoChunk(declaration + """
				local n = "untouched"
				local ok = pcall(function() h:Assign(ref n, ref h.Position) end)
				local before = n
				n = "reassigned"
				local p
				h:Assign(ref n, ref p)
				return ok, before, n
				""", "setup.lua");
			CollectionAssert.AreEqual(new object[] { false, "untouched", 2 }, result.Values);
			Assert.AreEqual(1, host.Calls);
		}

		[TestMethod]
		public void ExplicitInOutUsesTheSameWritableStorage()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			var result = env.DoChunk("local p = clone(host.Position) host:InOut(ref p) return p.X", "inout.lua");
			Assert.AreEqual(3, result[0]);
		}

		[TestMethod]
		public void DelegateObservesOriginalBoxAndReturnsNoExtraValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var host = new Host();
			env["add"] = (Change)host.Add;
			object box = new Point(7);
			env["box"] = box;
			var result = env.DoChunk("local ok = pcall(function() add(box) end) assert(not ok) return add(ref box)", "delegate.lua");
			Assert.AreEqual(8, ((Point)box).X);
			Assert.AreEqual(0, result.Count);
		}
	}
}
