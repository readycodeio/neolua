using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class IntegerParsingTests : TestHelper
	{
		[TestMethod]
		public void PositiveDecimalLiteralsWidenToSignedLong()
			=> TestCode("return 2147483648, 4294967295", 2147483648L, 4294967295L);

		[TestMethod]
		public void HexLiteralsKeepOnlyTheLow64Bits()
			=> TestCode("return 0x1000000000000002a, 0xdeadbeef8000000000000001", 42, -9223372036854775807L);

		[TestMethod]
		public void SignedHexStringsWrapBeforeApplyingTheSign()
			=> TestCode("""
				return tonumber('  +0XFFFFFFFF  '), tonumber('-0xffffffffffffffff'),
				       tonumber('-0x8000000000000000'), tonumber('0xFFFFFFFFFFFFFFFFFFFFFFFF')
				""", 4294967295L, 1, long.MinValue, -1);

		[TestMethod]
		public void ExplicitBasesAlwaysWrapIncludingDecimal()
			=> TestCode("""
				return tonumber(' -ffffffffffffffff ', 16), tonumber('18446744073709551616', 10),
				       tonumber('18446744073709551617', 10), tonumber('9223372036854775808', 10),
				       tonumber('3w5e11264sgsg', 36)
				""", 1, 0, 1, long.MinValue, 0);

		[TestMethod]
		public void ExplicitBasesRequireIntegerDigits()
			=> TestCode("""
				return tonumber('2.5', 16), tonumber('1e3', 10), tonumber('1p2', 16),
				       tonumber('ffffffffffffffffffffffffq', 16)
				""", null, null, null, null);

		[TestMethod]
		public void SignedDecimalStringsPreserveBothIntegerBoundaries()
			=> TestCode("""
				return tonumber(' -9223372036854775808 '), tonumber('-9223372036854775807'),
				       tonumber('+9223372036854775807'), tonumber('-2147483648'), tonumber('2147483647')
				""", long.MinValue, -9223372036854775807L, long.MaxValue, int.MinValue, int.MaxValue);

		[TestMethod]
		public void OutOfRangeDecimalMagnitudesBecomeFloats()
			=> TestCode("""
				return 9223372036854775808, -9223372036854775808, tonumber('9223372036854775808'),
				       tonumber('-9223372036854775809'), tonumber('18446744073709551616')
				""", 9223372036854775808.0, -9223372036854775808.0, 9223372036854775808.0,
				-9223372036854775808.0, 18446744073709551616.0);

		[TestMethod]
		public void ImplicitBaseStillAcceptsFractionsAndExponents()
			=> TestCode("return tonumber('0x2.5'), tonumber('1e3')", 2.3125, 1000.0);

		[TestMethod]
		public void EmptyOrSignOnlyNumeralsReturnNil()
			=> TestCode("""
				return tonumber(''), tonumber('  '), tonumber('+'), tonumber('-'),
				       tonumber('0x'), tonumber('-0x'), tonumber('  - ', 16)
				""", null, null, null, null, null, null, null);

		[TestMethod]
		public void QuotedMinimumIntegerReloadsAsAnInteger()
			=> TestCode("""
				local source = string.format("%q", math.mininteger)
				local value = load("return " .. source)()
				return source, value, math.type(value)
				""", "0x8000000000000000", long.MinValue, "integer");

		[TestMethod]
		public void QuotingAdjacentIntegersPreservesEachArgument()
			=> TestCode("""
				local source = string.format("%q,%q,%q", math.maxinteger, math.mininteger, math.mininteger + 1)
				return load("return " .. source)()
				""", long.MaxValue, long.MinValue, -9223372036854775807L);

		[TestMethod]
		public void ClrParserKeepsUnsignedAndFractionalConversions()
		{
			using var lua = new Lua();
			Assert.AreEqual(ulong.MaxValue, lua.ParseNumber("0xffffffffffffffff"));
			Assert.AreEqual(2.3125, lua.CreateEnvironment<LuaGlobal>().LuaToNumber("2.5", 16));
		}
	}
}
