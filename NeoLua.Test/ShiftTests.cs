using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ShiftTests : TestHelper
	{
		[TestMethod]
		public void SmallOperandsUseTheFullLuaIntegerWidth()
		{
			TestCode("return 1 << 31, 1 << 32, 1 << 63, (1 << 31) >> 31, -1 >> 1, -1 >> 63",
				2147483648L, 4294967296L, long.MinValue, 1, long.MaxValue, 1);
		}

		[TestMethod]
		public void NegativeCountsReverseDirection()
		{
			TestCode("return 16 << -2, 3 >> -2, -1 << -63, 1 >> -63, -1 << 0, -1 >> 0",
				4, 12, 1, long.MinValue, -1, -1);
		}

		[TestMethod]
		public void OversizedCountsAreCheckedBeforeNarrowingOrNegating()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["min"] = long.MinValue;
			env["max"] = long.MaxValue;
			TestResult(env.DoChunk("""
				local function shift(n) return -1 << n, -1 >> n end
				local a, b = shift(min)
				local c, d = shift(max)
				return a, b, c, d, 1 << 64, -1 >> 64, 1 >> -64, -1 << -64,
				       1 << 4294967296, -1 >> -4294967296, 1.0 << 2^30
				""", "test.lua"), 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0L);
		}

		[TestMethod]
		[DataRow(LuaIntegerType.Int16, 15, short.MaxValue, short.MinValue, (short)0)]
		[DataRow(LuaIntegerType.Int32, 31, int.MaxValue, int.MinValue, 0)]
		[DataRow(LuaIntegerType.Int64, 63, long.MaxValue, long.MinValue, 0)]
		public void DynamicOperandsUseTheConfiguredWidth(LuaIntegerType type, int count, object max, object min, object zero)
		{
			using var lua = new Lua(type, LuaFloatType.Double);
			var env = lua.CreateEnvironment();
			env["count"] = count;
			TestResult(env.DoChunk("""
				local function shift(x, n) return x >> 1, x << n, x >> -n, x << (n + 1) end
				return shift(-1, count)
				""", "test.lua"), max, min, min, zero);
		}

		[TestMethod]
		[DataRow("1 << 1.5")]
		[DataRow("2.5 >> 1")]
		[DataRow("1 << (0/0)")]
		[DataRow("1 >> 0x1p63")]
		public void BothOperandsMustRepresentIntegers(string expression)
			=> TestCode($"local ok = pcall(function() return {expression} end) return ok", false);

		[TestMethod]
		public void FloatOperandsAreEvaluatedBeforeCheckingTheIntegerRange()
			=> TestCode("""
				local called = false
				local function count() : double called = true return 1.0 end
				local ok = pcall(function() return 1.5 >> count() end)
				return ok, called, -0x1p63 >> 63, 1 << 2.0
				""", false, true, 1L, 4);

		[TestMethod]
		public void TypedOperandsRunOnceInSourceOrder()
		{
			TestCode("""
				local calls = ""
				local function arg(label, value) : int
					calls = calls .. label
					return value
				end
				return arg("a", -1) << arg("b", -1), calls
				""", long.MaxValue, "ab");
		}
	}
}
