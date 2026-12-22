using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class FloorDivisionTests : TestHelper
	{
		[TestMethod]
		public void IntegersRoundDownOnlyForNegativeNonintegralQuotients()
		{
			TestCode("return -7 // 3, 7 // -3, -7 // -3, 7 // 3, -6 // 3, 6 // -3", -3, -3, 2, 2, -2, -2);
		}

		[TestMethod]
		public void DynamicOperandsPreserveIntegerPrecisionAndNumericKinds()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["wide"] = 9007199254740993L;
			env["min"] = long.MinValue;
			env["s"] = (short)-7;
			env["t"] = (short)3;
			env["single"] = 3.5f;
			TestResult(env.DoChunk("""
				local function div(a,b) return a // b end
				return div(-7, 3), div(7, -3), div(wide, 1), div(min, 3), div(1, min),
				       div(s, t), div(single, -1.5), div(7, -2.5), div(single, 2)
				""", "test.lua"), -3, -3, 9007199254740993L, -3074457345618258603L, -1L,
				(short)-3, -3.0, -3.0, 1.0f);
		}

		[TestMethod]
		public void MinimumIntegerDividedByMinusOneWrapsInItsStorageWidth()
		{
			using var lua = new Lua(LuaIntegerType.Int32, LuaFloatType.Double);
			var env = lua.CreateEnvironment();
			env["i"] = int.MinValue;
			env["l"] = long.MinValue;
			TestResult(env.DoChunk("return i // -1, l // -1", "test.lua"), int.MinValue, long.MinValue);
		}

		[TestMethod]
		public void IntegerZeroRaisesALuaError()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local ok, err = pcall(function() return 7 // 0 end)
				return ok, tostring(err)
				""", "test.lua");
			Assert.AreEqual(2, result.Count);
			Assert.IsFalse((bool)result[0]);
			StringAssert.EndsWith((string)result[1], "attempt to divide by zero");
		}

		[TestMethod]
		public void MixedAndFloatingOperandsFloorTheFloatingQuotient()
		{
			TestCode("return 3.5 // 1.5, 3.5 // -1.5, 7 // -2.5, 5.2 // 2, 7 / 2", 2.0, -3.0, -3.0, 2.0, 3.5);
		}

		[TestMethod]
		public void FloatingZeroPreservesInfinityNanAndSignedZero()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("return 1 // 0.0, -1.0 // 0, 0.0 // 0, -0.0 // 3", "test.lua");
			TestResult(result, double.PositiveInfinity, double.NegativeInfinity, double.NaN, -0.0);
			Assert.IsTrue(double.IsNegative((double)result[3]));
		}

		[TestMethod]
		public void TypedOperandsRunOnceInSourceOrder()
		{
			TestCode("""
				local calls = ""
				local function arg(label, value) : int
					calls = calls .. label
					return value
				end
				return arg("a", -7) // arg("b", 3), calls
				""", -3, "ab");
		}

		[TestMethod]
		public void HostAndTableOperatorsKeepTheirOwnSemantics()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local t = setmetatable({}, { __idiv = function(a,b) return -b end })
				return host // 3, t // 3
				""", "test.lua"), -42, -3);
		}

		public sealed class Host
		{
			public static int operator /(Host left, int right) => -42;
		}
	}
}
