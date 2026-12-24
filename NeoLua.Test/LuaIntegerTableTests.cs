using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaIntegerTableTests : TestHelper
	{
		private sealed class HostTable : LuaTable
		{
			public object Key { get; private set; }
			public object Assigned { get; private set; }

			protected override object OnIndex(object key) => key.GetType().Name;
			protected override bool OnNewIndex(object key, object value)
			{
				Key = key;
				Assigned = value;
				return true;
			}
		}

		[TestMethod]
		public void HostTableOverridesReceiveClrIntegers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var table = new HostTable();
			env["t"] = table;
			var result = env.DoChunk("t[1] = 4294967297; return t[2], t[4294967297]", "host.lua");
			Assert.AreEqual(1, table.Key);
			Assert.AreEqual(4294967297L, table.Assigned);
			TestResult(result, "Int32", "Int64");
		}

		[TestMethod]
		public void HostConversionProjectsTheFirstResult()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("return 42", "host.lua");
			Assert.AreEqual(42, Lua.RtConvertValue(result, typeof(object)));
			Assert.AreEqual(new LuaInteger(42), result.Raw(0));
		}

		[TestMethod]
		public void NumericKeysShareArrayAndHashSlots()
		{
			var table = new LuaTable();
			foreach (var key in new[] { 2L, 1L, 0L, -1L, 4294967297L, long.MinValue })
			{
				table[new LuaInteger(key)] = "first";
				Assert.IsTrue(table.ContainsKey(key));
				Assert.AreEqual("first", table[(double)key]);
				table[key] = "second";
				Assert.AreEqual("second", table[new LuaInteger(key)]);
			}
			Assert.AreEqual(2, table.Length);
			Assert.AreEqual(6, table.Values.Count);
			Assert.AreEqual("second", table[1]);
			table[new LuaInteger(9007199254740993L)] = "odd";
			Assert.IsFalse(table.ContainsKey(9007199254740992.0));
			table[1.0] = null;
			Assert.IsFalse(table.ContainsKey(new LuaInteger(1)));
		}

		[TestMethod]
		public void LuaIterationPreservesIntegerKeysAndValuesAcrossDeletion()
		{
			var table = new LuaTable { [1] = new LuaInteger(3), [4294967297L] = new LuaInteger(5) };
			Assert.IsTrue(table.TryNext(null, out var first, out var value));
			Assert.AreEqual(new LuaInteger(1), first);
			Assert.AreEqual(new LuaInteger(3), value);
			Assert.AreEqual(1, table.NextKey(null));
			Assert.AreEqual(4294967297L, table.NextKey(first));
			Assert.IsTrue(table.TryNext(first, out var second, out value));
			Assert.AreEqual(new LuaInteger(4294967297L), second);
			Assert.AreEqual(new LuaInteger(5), value);
			table[second] = null;
			Assert.IsTrue(table.TryNext(second, out var last, out _));
			Assert.IsNull(last);
			Assert.IsFalse(table.TryNext(1.0, out _, out _));
		}

		[TestMethod]
		public void HostReadersExposeCompactValuesAndKeepHostLongs()
		{
			var table = new LuaTable { [1] = new LuaInteger(3), ["x"] = new LuaInteger(4),
				[-1] = new LuaInteger(4294967297L), ["host"] = 5L };
			Assert.AreEqual(3, table.GetArrayValue(1));
			Assert.AreEqual(4, table.GetMemberValue("x"));
			Assert.AreEqual(4294967297L, table.GetValue(-1L));
			Assert.AreEqual(5L, table["host"]);
			Assert.AreEqual(4, table.Members["x"]);
			Assert.IsTrue(table.Members.Values.Contains(4));
			Assert.IsTrue(table.ArrayList.Contains(3));
			Assert.AreEqual(3, table.ArrayList[0]);
			CollectionAssert.AreEqual(new object[] { 3 }, table.ArrayList.ToArray());
			CollectionAssert.AreEquivalent(new object[] { 3, 4, 4294967297L, 5L },
				((IDictionary<object, object>)table).Values.ToArray());
			Assert.AreEqual(4, table.Single(pair => Equals(pair.Key, "x")).Value);
			dynamic host = table;
			Assert.AreEqual(3, (object)host[1]);
			Assert.AreEqual(4, (object)host.x);
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void LuaAndClrIntegersRemainDistinctAfterTableAccess(bool typed)
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var table = new LuaTable { ["host"] = 3, ["divisor"] = 2 };
			var chunk = lua.CompileChunk("""
				t.x = 3
				t[1] = t.x
				t[-1] = t[1]
				t.hostCopy = t.host
				t.max = 2147483647
				local proxy = setmetatable({}, { __index = t })
				return t.x / t.divisor, t[1] / t.divisor, rawget(t, -1) / t.divisor,
					proxy.x / t.divisor, t.hostCopy / t.divisor, t.max + t.divisor
				""", "table.lua", null, new KeyValuePair<string, System.Type>("t", typed ? typeof(LuaTable) : typeof(object)));
			TestResult(env.DoChunk(chunk, table), 1.5, 1.5, 1.5, 1.5, 1, 2147483649L);
			Assert.AreEqual(3, table["x"]);
			Assert.AreEqual(3, table[1]);
		}

		[TestMethod]
		public void DirectClrPropertyReceivesCompactValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var table = new PropertyTable();
			env["t"] = table;
			env.DoChunk("t['Value'] = 3", "property.lua");
			Assert.AreEqual(3, table.Value);
			env.DoChunk("t.Value = 4294967297", "property.lua");
			Assert.AreEqual(4294967297L, table.Value);
		}

		private sealed class PropertyTable : LuaTable
		{
			[LuaMember]
			public object Value { get; set; }
		}

		[TestMethod]
		public void ClrTableFunctionsExposeCompactResultsWithoutChangingStoredValues()
		{
			var table = new LuaTable { [1] = new LuaInteger(3), [2] = 5L, [3] = new LuaInteger(4294967297L) };
			TestResult(LuaTable.unpack(table), 3, 5L, 4294967297L);
			TestResult(LuaTable.unpack(table, 2), 5L, 4294967297L);
			TestResult(LuaTable.unpack(table, 3, 4), 4294967297L, null);
			TestResult(LuaTable.collect(table), 3, 5L, 4294967297L);
			TestResult(LuaTable.collect(table, 2), 5L, 4294967297L);
			table[100] = new LuaInteger(7);
			TestResult(LuaTable.collect(table, 1, 100), 3, 5L, 4294967297L, 7);
			CollectionAssert.AreEqual(new object[] { 3, 5L, 4294967297L, 7 },
				LuaTable.collect(table, 1, 100, System.Array.Empty<object>()));
			Assert.AreEqual(new LuaInteger(3), table.GetArrayValueCore(1));
		}

		[TestMethod]
		public void ClrRemoveReturnsCompactValuesAndKeepsEnumerationConsistent()
		{
			var table = new LuaTable { [1] = new LuaInteger(3), [2] = 5L, [3] = new LuaInteger(4294967297L) };
			Assert.AreEqual(3, LuaTable.remove(table, 1));
			Assert.AreEqual(4294967297L, LuaTable.remove(table));
			Assert.AreEqual(1, table.Values.Count);
			CollectionAssert.AreEqual(new object[] { 5L }, table.Values.Values.ToArray());
			Assert.IsFalse(table.Values.Values.Contains(5));
			Assert.IsTrue(table.Values.Values.Contains(5L));
			table.ArrayList.Clear();
			Assert.AreEqual(0, table.Values.Count);
		}

		[TestMethod]
		public void LuaTableFunctionAliasesKeepTheOriginalValueKinds()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["hostInt"] = 5;
			env["hostLong"] = 7L;
			env["divisor"] = 2;
			TestResult(env.DoChunk("""
				local t = { 3, hostInt, hostLong }
				local unpack, collect, remove = table.unpack, table.collect, table.remove
				local a, b, c = unpack(t)
				local d, e, f = collect(t, 1, 3)
				return a/divisor, b/divisor, c/divisor, d/divisor, e/divisor, f/divisor,
					remove(t, 1)/divisor, remove(t)/divisor, remove(t)/divisor
				""", "table-functions.lua"), 1.5, 2, 3L, 1.5, 2, 3L, 1.5, 3L, 2);
		}

		[TestMethod]
		public void MetamethodsReceiveLuaIntegerKeys()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["divisor"] = 2;
			env["hostKey"] = 1;
			TestResult(env.DoChunk("""
				local written
				local t = setmetatable({}, {
					__index = function(_, k) return k end,
					__newindex = function(_, k) written = k end
				})
				t[1] = true
				local a, b = table.unpack(t, 1, 2)
				local key = written
				t[hostKey] = true
				return t[1]/divisor, key/divisor, a/b, written/divisor, t[hostKey]/divisor
				""", "metamethod-keys.lua"), 0.5, 0.5, 0.5, 0, 0);
		}

		[TestMethod]
		public void ConcatAndMoveGenerateLuaIntegerKeys()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["divisor"] = 2;
			TestResult(env.DoChunk("""
				local first, written
				local t = setmetatable({}, {
					__index = function(_, k) return k end,
					__newindex = function(_, k, v)
						if not first then first, written = v, k end
					end
				})
				table.move(t, 1, 2, 3)
				local keys = setmetatable({}, { __index = function(_, k) return k/divisor end })
				return first/divisor, written/divisor, table.concat(keys, "", 1, 1)
				""", "sequence-keys.lua"), 0.5, 1.5, "0.5");
		}

		[TestMethod]
		public void SortOrdersMixedNumericValuesWithoutChangingTypesOrLosingPrecision()
		{
			var table = new LuaTable { [1] = new LuaInteger(9007199254740993L),
				[2] = 9007199254740992.0, [3] = 4L, [4] = new LuaInteger(3), [5] = 2 };
			LuaTable.sort(table);
			CollectionAssert.AreEqual(new object[] { 2, 3, 4L, 9007199254740992.0, 9007199254740993L },
				table.ArrayList.ToArray());
			Assert.AreEqual(new LuaInteger(3), table.GetArrayValueCore(2));
			Assert.AreEqual(3, table.ArrayList.ElementAtOrDefault(1));
			Assert.IsTrue(table.Values.Values.Contains(3));
			Assert.IsFalse(table.Values.Values.Contains(3L));
		}

		[TestMethod]
		public void TableFunctionsPreserveLuaIntegers()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["divisor"] = 2;
			TestResult(env.DoChunk("""
				local t = { 5, 3 }
				table.sort(t)
				local a = table.unpack(t, 2, 2)
				local i, x = next(t)
				for k, v in ipairs(t) do
					return i / divisor, x / divisor, k / divisor, v / divisor, a / divisor
				end
				""", "iteration.lua"), 0.5, 1.5, 0.5, 1.5, 2.5);
		}
	}
}
