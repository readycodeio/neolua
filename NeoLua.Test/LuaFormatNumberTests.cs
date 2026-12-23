using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaFormatNumberTests : TestHelper
	{
		[TestMethod]
		public void HexadecimalAndQuotedFloatsRoundTrip()
			=> TestCode("""
				local function check(x)
					return tonumber(string.format("%A", x)) == x and load(string.format("return %q", x))() == x
				end
				return check(0.1), check(math.pi), check(-45/247), check(1e30), check(3e-20)
				""", true, true, true, true, true);

		[TestMethod]
		public void QuotedNewlineRoundTrips()
			=> TestCode("""
				local x = '"\237lo"\n\\'
				return load(string.format("return %q", x))() == x
				""", true);

		[TestMethod]
		public void QuotedExtremeNumbersRoundTrip()
			=> TestCode("""
				local function check(x)
					local y = load(string.format("return %q", x))()
					return y == x and math.type(y) == math.type(x)
				end
				return check(math.mininteger), check(math.maxinteger), check(1/0), check(-1/0), check(1.0), check(-0.0)
				""", true, true, true, true, true, true);

		[TestMethod]
		public void LargePrecisionKeepsExactDigits()
			=> TestCode("""
				return string.format("%.99f|%.15a",0.125,0.5)
				""", "0.125" + new string('0', 96) + "|0x1.000000000000000p-1");

		[TestMethod]
		public void FixedAndScientificRespectSignWidthAndPrecision()
			=> TestCode("""
				return string.format("%+#014.0f|%-08.2f|% .0E|%.2e|%.2E|%f",100,1.5,100,0.001,1e100,-0.0)
				""", "+000000000100.|1.50    | 1E+02|1.00e-03|1.00E+100|-0.000000");

		[TestMethod]
		public void ScientificUsesTwoOrMoreExponentDigits()
			=> TestCode("""
				return string.format("%+012.2e|%#.0E|%e", 1.5, 0, 1000000)
				""", "+0001.50e+00|0.E+00|1.000000e+06");

		[TestMethod]
		public void GeneralUsesSignificantDigitsAndKeepsTrailingZerosOnlyWithHash()
			=> TestCode("""
				return string.format("%#.4g|%#.3G|%.0g|%.4g|%#.4g|%#g|%.2g",0.000123,1234,12,0.00001,99.999,0,9.99)
				""", "0.0001230|1.23E+03|1e+01|1e-05|100.0|0.00000|10");

		[TestMethod]
		public void HexadecimalPreservesTheSignAndEverySignificantBit()
			=> TestCode("""
				return string.format("%a|%A|%a|%a|%A", 0.1, math.pi, -0.0, 1, 2^-1074)
				""", "0x1.999999999999ap-4|0X1.921FB54442D18P+1|-0x0p+0|0x1p+0|0X1P-1074");

		[TestMethod]
		public void HexadecimalRoundsTiesToEvenAndPadsAfterPrefix()
			=> TestCode("""
				return string.format("%+#012.0a|%.1A|%.1a|%-12.3a",1.5,1.03125,1.09375,-0.5)
				""", "+0x00002.p+0|0X1.0P+0|0x1.2p+0|-0x1.000p-1 ");

		[TestMethod]
		public void NonFiniteValuesUseLuaSpellingAndSpacePadding()
			=> TestCode("""
				return string.format("%+08G|%f|%a|%E",1/0,-1/0,0/0,0/0)
				""", "    +INF|-inf|-nan|-NAN");

		[TestMethod]
		public void QuoteEscapesControlsAndDisambiguatesFollowingDigits()
			=> TestCode("""
				return string.format("%q", '"\237lo"\n\\\0\1\0023\5\0009\r\t\127\255')
				""", "\"\\\"\u00edlo\\\"\\\n\\\\\\0\\1\\0023\\5\\0009\\13\\9\\127\u00ff\"");

		[TestMethod]
		public void QuotedBinaryStringsRoundTrip()
			=> TestCode("""
				local x = "\0\1\0023\5\0009"
				return load(string.format("return %q", x))() == x
				""", true);

		[TestMethod]
		public void QuoteDistinguishesLiteralsFromStrings()
			=> TestCode("""
				return string.format("%q|%q|%q|%q|%q|%q|%q|%q",true,false,nil,"1",1,1.0,math.mininteger,math.maxinteger)
				""", "true|false|nil|\"1\"|1|0x1p+0|0x8000000000000000|9223372036854775807");

		[TestMethod]
		public void QuoteEncodesSpecialNumbersAsLuaExpressions()
			=> TestCode("""
				return string.format("%q|%q|%q|%q|%q",0/0,1/0,-1/0,-0.0,0.1)
				""", "(0/0)|1e9999|-1e9999|-0x0p+0|0x1.999999999999ap-4");

		[TestMethod]
		public void QuoteRejectsValuesWithoutLiterals()
			=> TestCode("""
				return pcall(string.format, "%q%q", false, {})
				""", false, "bad argument #3 to 'string.format' (value has no literal form)");
	}
}
