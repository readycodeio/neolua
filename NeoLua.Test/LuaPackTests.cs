using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaPackTests : TestHelper
	{
		[TestMethod]
		public void NativeSizesAndByteOrderFollowTheHost()
			=> TestCode("""
				return string.packsize("l"), string.packsize("T"), string.packsize("ihjfdn"),
					string.pack("> = H", 0x1234), string.packsize("! x Xj")
				""", Marshal.SizeOf<CLong>(), IntPtr.Size, 34, BitConverter.IsLittleEndian ? "4\u0012" : "\u00124", 8);

		[TestMethod]
		public void MixedEndianFieldsUseExactBytesAndPreserveLuaTypes()
			=> TestCode("""
				local f = string.pack
				local function args() return ">i3 <I2 >f <d", -2, "0x1234", 1.5, -2 end
				local data = f(args())
				return data, string.unpack(">i3 <I2 >f <d", data)
				""", "\u00ff\u00ff\u00fe4\u0012\u003f\u00c0\0\0\0\0\0\0\0\0\0\u00c0", -2, 0x1234, 1.5, -2.0, 18);

		[TestMethod]
		public void WideIntegersDistinguishSignAndZeroExtension()
			=> TestCode("""
				local data = string.pack(">i9 >I9 <i16", -1, -1, math.mininteger)
				return data, string.unpack(">i9 >I9 <i16", data)
				""", new string('\u00ff', 9) + "\0" + new string('\u00ff', 8) + new string('\0', 7) + "\u0080" + new string('\u00ff', 8),
				-1, -1, long.MinValue, 35);

		[TestMethod]
		public void AlignmentUsesAbsolutePositionAndDoesNotConsumeAnArgument()
			=> TestCode("""
				local fmt = ">!4 x Xh I4 c1 Xi4"
				local data = fmt:pack(5,"a")
				return data, fmt:packsize(), (">!4 I4 c1 Xi4"):unpack(data, -10)
				""", "\0\0\0\0\0\0\0\u0005a\0\0\0", 12, 5, "a", 13);

		[TestMethod]
		public void VariableLengthStringsUpdateAlignmentAndKeepEmbeddedBytes()
			=> TestCode("""
				local fmt = ">!4 c2 s2 z I4"
				local data = string.pack(fmt, "a", "b\0\255", 42, 3)
				return data, string.unpack(fmt, data)
				""", "a\0\0\u0003b\0\u00ff42\0\0\0\0\0\0\u0003", "a\0", "b\0\u00ff", "42", 3, 17);

		[TestMethod]
		public void EmptyFieldsAndClippedPositionsReturnTheNextIndex()
			=> TestCode("""
				return string.unpack("", "abc", 0), string.unpack("", "abc", math.mininteger),
					string.unpack("c0\0?", "abc", 4)
				""", 1, 1, "", 4);

		[TestMethod]
		public void FixedSizeCalculationsCanReachTheLuaLimitWithoutAllocating()
			=> TestCode("""return string.packsize("c2147483639i8")""", int.MaxValue);

		[TestMethod]
		public void EmptyFieldsStillCountAgainstTheLuaResultLimit()
			=> TestCode("""
				local ok, err = pcall(function() string.unpack(string.rep("c0", 1000000), "") end)
				return ok, err
				""", false, "stack overflow (too many results)");

		[TestMethod]
		public void MissingAndNonNumericValuesReportTheCorrectArgument()
			=> TestCode("""
				local ok, err = pcall(string.pack, ">B x Xh i", 42)
				return ok, err, pcall(string.pack, "B", false)
				""", false, "bad argument #3 to 'string.pack' (number expected, got nil)",
				false, "bad argument #2 to 'string.pack' (number expected, got boolean)");

		[TestMethod]
		[DataRow("pack, 'i1', 128", "integer overflow")]
		[DataRow("pack, 'I7', -1", "unsigned overflow")]
		[DataRow("pack, 'i', 1.25", "number has no integer representation")]
		[DataRow("pack, 'z', 'a\\0'", "string contains zeros")]
		[DataRow("pack, 'c1', 'aa'", "string longer than given size")]
		[DataRow("pack, 's1', string.rep('a', 256)", "string length does not fit")]
		[DataRow("pack, 'Xi17'", "(17) out of limits [1,16]")]
		[DataRow("pack, 'Xc1'", "invalid next option")]
		[DataRow("pack, '!4i3', 1", "alignment not power of 2")]
		[DataRow("pack, 'c2000000000', ''", "format result too large")]
		[DataRow("packsize, 'c2000000000c2000000000'", "format result too large")]
		[DataRow("packsize, 's'", "variable-length format")]
		[DataRow("packsize, 'c'", "missing size")]
		[DataRow("packsize, 'c1000000000000000000000'", "invalid format option")]
		[DataRow("packsize, false", "string expected, got boolean")]
		[DataRow("unpack, 'z', 'abc'", "unfinished string")]
		[DataRow("unpack, '', '', math.maxinteger", "initial position out of string")]
		[DataRow("unpack, 'i16', string.rep('\\3', 16)", "16-byte integer does not fit")]
		[DataRow("unpack, 's8', string.rep('\\255', 8)", "data string too short")]
		[DataRow("unpack, 'c2000000000', 'x'", "data string too short")]
		public void ErrorsAreVisibleToProtectedCalls(string call, string reason)
			=> TestCode($"local ok, err = pcall(string.{call}) return ok, string.find(err, \"{reason}\", 1, true) ~= nil",
				false, true);
	}
}
