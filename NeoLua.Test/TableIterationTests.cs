using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableIterationTests : TestHelper
	{
		[TestMethod]
		[DataRow("next, t")]
		[DataRow("pairs(t)")]
		public void DeleteEveryCurrentKey(string iterator)
			=> TestCode($$"""
				local t = { 1, 2, a=3, [0]=4, [-1]=5, [1.5]=6, [false]=7,
				            [math.mininteger]=8, [{}]=9, [function() end]=10 }
				local total = 0
				for k,v in {{iterator}} do
					total = total + v
					t[k] = nil
				end
				return total, next(t)
				""", 55, null);

		[TestMethod]
		public void NestedLoopsCanResumeFromMultipleDeletedKeys()
			=> TestCode("""
				local t = { a=1, b=2, c=3, d=4 }
				local outer, inner = 0, 0
				for k in pairs(t) do
					outer = outer + 1
					if outer == 1 then
						for j in pairs(t) do
							inner = inner + 1
							rawset(t,j,nil)
							if inner == 2 then break end
						end
					end
				end
				return outer, inner
				""", 3, 2);

		[TestMethod]
		public void PairsReturnsTheBuiltinNextAndTable()
			=> TestCode("""
				local t = {a=1}
				local f,s,k = pairs(t)
				local key,value = f(s,k)
				return rawequal(f,next), rawequal(s,t), k, key, value, f(s,key)
				""", true, true, null, "a", 1, null);

		[TestMethod]
		public void PairsInvokesRawMetamethodAndAdjustsToThreeResults()
			=> TestCode("""
				local t = setmetatable({}, {__pairs=function(...)
					return select('#',...), (...), 42, 'ignored'
				end})
				local n,s,k = pairs(t)
				return n, rawequal(t,s), k, select('#',pairs(t))
				""", 1, true, 42, 3);

		[TestMethod]
		public void PairsPadsShortMetamethodResults()
			=> TestCode("return pairs(setmetatable({}, {__pairs=function() return 7 end}))", 7, null, null);

		[TestMethod]
		public void IterationBypassesIndexHandlers()
			=> TestCode("""
				local function fail() error('unexpected index') end
				local mt = setmetatable({__index=fail}, {__index=fail})
				local t = setmetatable({}, mt)
				local f,s,k = pairs(t)
				return f(s,k)
				""", new object[] { null });

		[TestMethod]
		[DataRow("'missing'")]
		[DataRow("1.0")]
		[DataRow("0/0")]
		[DataRow("{}")]
		public void InvalidCursorRaisesLuaError(string key)
			=> TestCode($$"""
				local ok,err = pcall(next,{1},{{key}})
				return ok, string.find(err, "invalid key to 'next'", 1, true) ~= nil
				""", false, true);

		[TestMethod]
		public void AllocatedArrayHoleRemainsAValidCursor()
			=> TestCode("local t = {1,2,3} t[2] = nil return next(t,2)", 3, 3);

		private readonly record struct Key(int Id, int Hash)
		{
			public override int GetHashCode() => Hash;
		}

		[TestMethod]
		[DataRow(0)]
		[DataRow(int.MaxValue)]
		public void CollidingDeadKeysKeepDistinctPositionsAndDisappearFromCollections(int hash)
		{
			// Value keys deliberately collide. Preboxed host objects use identity hashes.
			var first = LuaStruct.Box(new Key(1, hash));
			var middle = LuaStruct.Box(new Key(2, hash));
			var last = LuaStruct.Box(new Key(3, hash));
			var t = new LuaTable { [first] = 1, [middle] = 2, [last] = 3, ["end"] = 4 };
			var dict = (IDictionary<object, object>)t;
			t[first] = t[last] = null;
			Assert.AreEqual(middle, t.NextKey(LuaStruct.Box(new Key(1, hash))));
			Assert.AreEqual("end", t.NextKey(last));
			Assert.IsNull(t.NextKey(LuaStruct.Box(new Key(4, hash))));
			Assert.IsNull(t[first]);
			CollectionAssert.AreEqual(new object[] { middle, "end" }, dict.Keys.ToArray());
			CollectionAssert.AreEqual(new object[] { 2, 4 }, dict.Values.ToArray());
			Assert.AreEqual(2, dict.Count);
			GC.KeepAlive(first);
		}

		[TestMethod]
		public void ReinsertionUsesLiveCursorEvenWithAnOlderDeadKey()
		{
			var t = new LuaTable { ["a"] = 1, ["b"] = 2, ["c"] = 3, ["d"] = 4 };
			t["a"] = t["c"] = null;
			t["c"] = 5;
			Assert.AreEqual("b", t.NextKey("c"));
			t["c"] = null;
			Assert.AreEqual("b", t.NextKey("c"));
			Assert.IsFalse(t.Members.ContainsKey("c"));
			CollectionAssert.AreEqual(new[] { "b", "d" }, t.Members.Keys.ToArray());
		}

		[TestMethod]
		public void RepeatedReuseAndGrowthKeepHashChainsIntact()
		{
			var t = new LuaTable { [-1] = 1, [-2] = 2 };
			for (var i = 0; i < 500; i++)
			{
				t[-1] = null;
				Assert.AreEqual(-2, t.NextKey(-1L));
				t[-1] = i;
			}
			for (var i = 1; i <= 100; i++)
				t[i * 32] = i;
			for (var i = 1; i <= 100; i++)
				Assert.AreEqual(i, t[i * 32]);
			Assert.AreEqual(499, t[-1]);
		}

		[TestMethod]
		public void NextDoesNotExpandAStoredResultIntoExtraValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var value = new LuaResult(1, 2);
			env["t"] = new LuaTable { ["a"] = value };
			var result = env.DoChunk("return next(t)", "values.lua");
			Assert.AreEqual(2, result.Count);
			Assert.AreSame(value, result[1]);
		}

		[TestMethod]
		public void LiveCursorsSurviveCollection()
		{
			var table = new LuaTable { [new LuaTable()] = 1, [new string('x', 100000)] = 2,
				[new Key(3, 0)] = 3, [false] = 4 };
			var first = table.NextKey(null);
			var second = table.NextKey(first);
			var third = table.NextKey(second);
			table[first] = table[second] = table[third] = null;
			GC.Collect();
			Assert.AreEqual(false, table.NextKey(first));
			Assert.AreEqual(false, table.NextKey(second));
			Assert.AreEqual(false, table.NextKey(third));
		}

		private class HostTable : LuaTable
		{
			[LuaMember("missing")] public object Missing => null;
			[LuaMember("visible")] public int Visible => 42;
		}

		[TestMethod]
		public void RawTraversalReadsOnlyNonNilClassMembers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["t"] = new HostTable { MetaTable = new LuaTable { ["__index"] = new LuaTable { ["missing"] = 1 } } };
			TestResult(env.DoChunk("local k,v = next(t) return k,v,next(t,k)", "class.lua"), "visible", 42, null);
		}

		[MethodImpl(MethodImplOptions.NoInlining)]
		private static WeakReference[] AddAndDelete(LuaTable table)
		{
			var key = new LuaTable();
			var value = new object();
			var text = new string('x', 100000);
			object pair = (text, key);
			table[key] = table[text] = table[pair] = value;
			table[key] = table[text] = table[pair] = null;
			return new[] { new WeakReference(key), new WeakReference(value), new WeakReference(text) };
		}

		[TestMethod]
		public void DeadSlotsReleaseKeysAndValues()
		{
			var table = new LuaTable();
			var references = AddAndDelete(table);
			GC.Collect();
			GC.WaitForPendingFinalizers();
			GC.Collect();
			foreach (var reference in references)
				Assert.IsFalse(reference.IsAlive);
			Assert.IsNull(table.NextKey(null));
			GC.KeepAlive(table);
		}
	}
}
