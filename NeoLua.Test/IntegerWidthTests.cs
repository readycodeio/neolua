using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class IntegerWidthTests : TestHelper
	{
		[TestMethod]
		public void MathExposesSigned64BitBounds()
			=> TestCode("return math.mininteger, math.maxinteger", long.MinValue, long.MaxValue);

		[TestMethod]
		public void MinimumIntegerDividedByNegativeTwoStaysIntegral()
			=> TestCode("return math.mininteger // -2", 4611686018427387904L);

		[TestMethod]
		public void BoundsPromoteToDoubleInMixedArithmetic()
			=> TestCode("return math.mininteger + 0.0, math.maxinteger + 0.0", -9223372036854775808.0, 9223372036854775808.0);

		[TestMethod]
		[DataRow("2147483647 + 1", 2147483648L)]
		[DataRow("-2147483647 - 2", -2147483649L)]
		[DataRow("65536 * 65536", 4294967296L)]
		[DataRow("-(-2147483647 - 1)", 2147483648L)]
		public void ArithmeticCrosses32BitBounds(string expression, long expected)
			=> TestExpr(expression, expected);

		[TestMethod]
		[DataRow("9223372036854775807 + 1", long.MinValue)]
		[DataRow("(-9223372036854775807 - 1) - 1", long.MaxValue)]
		[DataRow("4611686018427387904 * 3", -4611686018427387904L)]
		[DataRow("-(-9223372036854775807 - 1)", long.MinValue)]
		public void ArithmeticWrapsAt64Bits(string expression, long expected)
			=> TestExpr(expression, expected);

		[TestMethod]
		public void DynamicArgumentsUseTheSameIntegerWidth()
		{
			TestCode("""
				local function compute(a,b,c,d)
					return a + 1, b - 1, c * c, -b, d * 3
				end
				return compute(2147483647, -2147483647 - 1, 65536, 4611686018427387904)
				""", 2147483648L, -2147483649L, 4294967296L, 2147483648L, -4611686018427387904L);
		}

		[TestMethod]
		public void CompactNumbersStillUseLuaWidthWhenNegatedOrDivided()
		{
			TestCode("""
				local function operands(n) return -n, n // -1 end
				return operands(-2147483647 - 1)
				""", 2147483648L, 2147483648L);
		}

		[TestMethod]
		public void TypeRecognizesWideIntegers()
			=> TestCode("return type(math.maxinteger), type(2147483648), type(1 << 32)", "number", "number", "number");

		[TestMethod]
		public void CompactResultsKeepSmallBoxesWithoutNarrowingLongInputs()
		{
			using var lua = new Neo.IronLua.Lua();
			var env = lua.CreateEnvironment();
			env["wide"] = 2L;
			TestResult(env.DoChunk("return 2 + 1, wide + 1, -wide, 1 + 2 * 3, 1 + 2 * 3 & 3", "test.lua"),
				3, 3L, -2L, 7, 3);
		}

		[TestMethod]
		public void BitwiseOperatorsBindBeforeComparisons()
			=> TestCode("return 0xffffffffffffffff & 35 == 35, 1 | 2 == 3, 5 ~ 3 == 6, 8 >> 1 == 4",
				true, true, true, true);

		[TestMethod]
		public void HexadecimalExponentsStayFloatingPoint()
			=> TestCode("""return math.type(0x1p63), math.maxinteger < 0x1p63, math.type(tonumber("0x1p2"))""",
				"float", true, "float");

		[TestMethod]
		public void ChainedProductsPreserveWideIntermediates()
		{
			TestCode("""
				local function power(i)
					local i2 = i*i
					return i2*i2*i2*i2*i2
				end
				return power(9), power(36), tonumber("10000000000", 36)
				""", 3486784401L, 3656158440062976L, 3656158440062976L);
		}

		[TestMethod]
		[DataRow("0xffffffff", 4294967295L)]
		[DataRow("0x7fffffffffffffff", long.MaxValue)]
		[DataRow("0x8000000000000000", long.MinValue)]
		public void HexLiteralsUseThe64BitSignBit(string literal, long expected)
			=> TestExpr(literal, expected);

		[TestMethod]
		public void AllOnesHexRepresentsMinusOne()
			=> TestCode("""
				return 0xffffffffffffffff == -1, tonumber("0xffffffffffffffff") == -1,
				       tonumber("-0xffffffffffffffff") == 1
				""", true, true, true);
	}
}
