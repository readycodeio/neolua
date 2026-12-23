using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaFormatTests : TestHelper
	{
		[TestMethod]
		public void CapturedFormatExpandsResultsAndPreservesTrailingNil()
			=> TestCode("""
				local f = string.format
				local function args() return "%s%%:%s-%s", nil, true, nil end
				return f(args()), f(123), ("%s"):format(nil)
				""", "nil%:true-nil", "123", "nil");

		[TestMethod]
		public void FormatRequiresAStringOrNumber()
			=> TestCode("""
				local f = string.format
				local a,b = pcall(f)
				local c,d = pcall(f,nil)
				return a,b,c,d,pcall(f,false)
				""", false, "bad argument #1 to 'string.format' (string expected, got no value)",
				false, "bad argument #1 to 'string.format' (string expected, got nil)",
				false, "bad argument #1 to 'string.format' (string expected, got boolean)");

		[TestMethod]
		public void MissingAndNilArgumentsDiffer()
			=> TestCode("""
				local ok,e = pcall(string.format, "%%%s%d", nil)
				return ok,e,pcall(string.format, "%d", nil)
				""", false, "bad argument #3 to 'string.format' (no value)",
				false, "bad argument #2 to 'string.format' (number expected, got nil)");

		[TestMethod]
		public void BytesAndStringsPreserveZerosAndApplyPadding()
			=> TestCode("""
				return string.format("\0%3c%-2c%s%-5.3s%.s", 256, -1, "a\0b", false, "skip")
				""", "\0  \0\udcff a\0bfal  ");

		[TestMethod]
		public void ModifiedStringRejectsZerosEvenAfterPrecision()
			=> TestCode("""
				return pcall(string.format, "%.1s", "a\0b")
				""", false, "bad argument #2 to 'string.format' (string contains zeros)");

		[TestMethod]
		public void SignedAndUnsignedUseAll64Bits()
			=> TestCode("""
				return string.format("%d %i %u %o %X", 0x8000000000000000,
					"9223372036854775807", -1, -1, -2)
				""", "-9223372036854775808 9223372036854775807 18446744073709551615 1777777777777777777777 FFFFFFFFFFFFFFFE");

		[TestMethod]
		public void IntegerFlagsRespectPrecisionAndPrefix()
			=> TestCode("""
				return string.format("%+ 08d|% 04i|%08.4d|%#06x|%#-6X|%#.3o|%#o",
					"0x2a", 7.0, -42, 42, 42, 8, 8)
				""", "+0000042| 007|   -0042|0x002a|0X2A  |010|010");

		[TestMethod]
		public void AlternateOctalKeepsWidthPaddingUntilPrecisionIsSpecified()
			=> TestCode("""
				return string.format("%#08o|%#08.2o", 8, 8)
				""", "00000010|     010");

		[TestMethod]
		[DataRow("%d", "0b10")]
		[DataRow("%o", " -0O10")]
		[DataRow("%100g", "bad")]
		public void NumericConversionsRequireLuaNumbers(string format, string value)
			=> TestCode($"return pcall(string.format, '{format}', '{value}')",
				false, "bad argument #2 to 'string.format' (number expected, got string)");

		[TestMethod]
		public void ZeroPrecisionSuppressesZeroExceptForAlternateOctal()
			=> TestCode("""
				return string.format("%.u|%+.0d|%#.0x|%#.0o|%#X", 0, 0, 0, 0, 0)
				""", "|+||0|0");

		[TestMethod]
		[DataRow("%c", "1.5")]
		[DataRow("%d", "2^63")]
		[DataRow("%x", "'1.25'")]
		public void IntegerConversionRequiresExactValue(string format, string value)
			=> TestCode($"return pcall(string.format, '{format}', {value})",
				false, "bad argument #2 to 'string.format' (number has no integer representation)");

		[TestMethod]
		[DataRow("%010c")]
		[DataRow("%.c")]
		[DataRow("%0.3s")]
		[DataRow("%#i")]
		[DataRow("%+u")]
		[DataRow("% x")]
		[DataRow("%100d")]
		[DataRow("%.100g")]
		[DataRow("%1-2d")]
		public void InvalidConversionSpecificationsAreRejected(string format)
			=> TestCode($"return pcall(string.format, '{format}', 10)",
				false, $"invalid conversion specification: '{format}'");

		[TestMethod]
		[DataRow("%", "invalid conversion '%' to 'format'")]
		[DataRow("%F", "invalid conversion '%F' to 'format'")]
		[DataRow("%*d", "invalid conversion '%*' to 'format'")]
		[DataRow("%10q", "specifier '%q' cannot have modifiers")]
		[DataRow("%000000000000000000000d", "invalid format (too long)")]
		public void UnsupportedFormatsFailWithLuaErrors(string format, string message)
			=> TestCode($"return pcall(string.format, '{format}', 10)", false, message);
	}
}
