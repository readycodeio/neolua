using System.Collections.Generic;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class NumericTableKeyTests : TestHelper
	{
		[TestMethod]
		[DataRow("0", "-0.0")]
		[DataRow("-1", "-1.0")]
		[DataRow("-2147483648", "-2147483648.0")]
		[DataRow("-2147483649", "-2147483649.0")]
		[DataRow("2147483648", "2147483648.0")]
		[DataRow("9007199254740992", "9007199254740992.0")]
		[DataRow("math.mininteger", "-0x1p63")]
		public void IntegralFloatSharesOneIntegerEntry(string integer, string number)
		{
			TestCode($$"""
				local i, f = {{integer}}, {{number}}
				local t = {[f] = 'first'}
				local initial = rawget(t, i)
				t[i] = 'second'
				local updated = t[f]
				local key = next(t)
				rawset(t, f, nil)
				return initial, updated, math.type(f), math.type(key), key == i, next(t) == nil
				""", "first", "second", "float", "integer", true, true);
		}

		[TestMethod]
		public void IntegerKeysAreNeverRoundedToDouble()
		{
			TestCode("""
				local t = {[9007199254740993] = 'odd', [9007199254740992.0] = 'even',
				           [math.maxinteger] = 'max', [math.mininteger] = 'min',
				           [0x1p63] = 'above', [-0x1.0000000000001p63] = 'below'}
				return t[9007199254740993], t[9007199254740992], t[math.maxinteger],
				       t[math.mininteger], t[0x1p63], t[-0x1.0000000000001p63]
				""", "odd", "even", "max", "min", "above", "below");
		}

		[TestMethod]
		public void ClrNumericKeysUseExactLuaValues()
		{
			IDictionary<object, object> t = new LuaTable();
			t[(uint)int.MaxValue] = "max";
			t[2147483648f] = "wide";
			t[9007199254740993UL] = "odd";
			t[ulong.MaxValue] = "unsigned";
			t[-1] = "negative";
			t[1.5f] = "fraction";
			t[float.PositiveInfinity] = "infinity";
			Assert.AreEqual("max", t[int.MaxValue]);
			Assert.AreEqual("wide", t[2147483648L]);
			Assert.AreEqual("odd", t[9007199254740993L]);
			Assert.AreEqual("unsigned", t[ulong.MaxValue]);
			Assert.AreEqual("negative", t[-1.0]);
			Assert.AreEqual("fraction", t[1.5]);
			Assert.AreEqual("infinity", t[double.PositiveInfinity]);
			Assert.IsTrue(t.ContainsKey((ulong)int.MaxValue));
			Assert.IsTrue(t.Remove(2147483648U));
			Assert.IsFalse(t.ContainsKey(2147483648.0));
		}

		[TestMethod]
		public void UnsignedKeysOutsideInt64ShareOnlyExactFloatValues()
		{
			var t = new LuaTable();
			const ulong limit = 1UL << 63;
			t[limit] = "exact";
			t[limit + 1] = "odd";
			t[ulong.MaxValue] = "max";
			Assert.AreEqual("exact", t[(double)limit]);
			t[(double)limit] = "updated";
			Assert.AreEqual("updated", t[limit]);
			Assert.AreEqual("odd", t[limit + 1]);
			Assert.IsNull(t[(double)ulong.MaxValue]);
		}

		[TestMethod]
		public void MissingKeysRetainTheirFloatTypeForMetamethods()
		{
			TestCode("""
				local seen
				local t = setmetatable({}, {
					__newindex = function(t, k, v) seen = math.type(k) end,
					__index = function(t, k) return math.type(k) end
				})
				t[1.0] = 42
				return seen, t[-1.0], next(t) == nil
				""", "float", "float", true);
		}

		[TestMethod]
		[DataRow("-1")]
		[DataRow("10000000000")]
		[DataRow("1.5")]
		public void DeletingAbsentKeyLeavesTableEmpty(string key)
			=> TestCode($"local t = {{}}; t[{key}] = nil; return next(t) == nil", true);

		[TestMethod]
		[DataRow("t[n] = 1")]
		[DataRow("rawset(t, n, 1)")]
		[DataRow("rawset(t, n, nil)")]
		[DataRow("t = {[n] = 1}")]
		public void NaNWriteFailsWithoutCreatingAKey(string write)
		{
			TestCode($$"""
				local t, n = {}, 0/0
				local ok, err = pcall(function() {{write}} end)
				return ok, not ok and string.find(err, "table index is NaN", 1, true) ~= nil,
				       rawget(t, n), next(t) == nil
				""", false, true, null, true);
		}

		[TestMethod]
		public void SingleNaNIsRejectedOnRawWrite()
		{
			var t = new LuaTable();
			Assert.ThrowsExactly<LuaRuntimeException>(() => LuaGlobal.LuaRawSet(t, float.NaN, 1));
			Assert.IsNull(LuaGlobal.LuaRawGet(t, float.NaN));
		}

		[TestMethod]
		public void NewIndexCanHandleNaNWithoutStoringIt()
		{
			TestCode("""
				local seen = false
				local t = setmetatable({}, {__newindex = function(t, k, v) seen = k ~= k and v == 42 end})
				t[0/0] = 42
				return seen, next(t) == nil
				""", true, true);
		}

		[TestMethod]
		public void UpdatingNumericValuesDoesNotInvalidatePairs()
		{
			TestCode("""
				local t = {[-1.0]=1, [0.0]=2}
				for k,v in pairs(t) do t[k] = v + 1 end
				return t[-1.0], t[0.0]
				""", 2, 3);
		}

		[TestMethod]
		public void NextRejectsFloatCursorForIntegerKey()
		{
			var t = new LuaTable { [0] = "a", [-1] = "b" };
			Assert.AreEqual(-1, t.NextKey(0));
			Assert.IsNull(t.NextKey(0.0));
			Assert.IsNull(t.NextKey(0.0f));
		}

		[TestMethod]
		public void NextAcceptsEquivalentIntegerStorageTypes()
		{
			TestCode("""
				local t = {1,2}
				local k = next(t)
				local wide = (math.maxinteger // math.maxinteger) * k
				local expected = next(t,k)
				return expected ~= nil and next(t,wide) == expected
				""", true);
		}

		[TestMethod]
		[DataRow("{[-1]=-1}", 1)]
		[DataRow("{[0]=0, [1]=1}", 2)]
		[DataRow("{[1]=1, [3]=3, [0]=0, [-2]=-2, [1.5]=1.5, [4000000000]=4000000000}", 6)]
		[DataRow("{[1]=1, [3]=3}; t[1]=nil", 1)]
		[DataRow("{[0]=0}; for i=1,32 do t[i]=i end", 33)]
		[DataRow("{[33.0]=33, [3]=3, [0]=0}; for i=1,32 do t[i]=i end", 34)]
		public void NextVisitsEachLiveKeyOnce(string table, int count)
		{
			TestCode($$"""
				local t = {{table}}
				local seen = {}
				local k, v
				for i=1,{{count}} do
					k,v = next(t,k)
					assert(k ~= nil and v == k and not seen[k])
					seen[k] = true
				end
				return next(t,k) == nil
				""", true);
		}
	}
}
