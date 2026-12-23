using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaByteLibraryTests : TestHelper
	{
		[TestMethod]
		public void ByteAndLengthCountUtf8AndPreservedBytes()
		{
			const string text = "é\U00010080\udcff\0";
			Assert.AreEqual(8, text.len());
			TestResult(text.@byte(0, -1), 195, 169, 240, 144, 130, 128, 255, 0);
			TestResult(text.@byte(-2), 255);
			TestResult(text.@byte(0));
		}

		[TestMethod]
		public void SubCanSplitMultibyteCharacters()
		{
			Assert.AreEqual("\udca9\udce2\udc82", "é€".sub(2, -2));
			Assert.AreEqual("é", "é€".sub(int.MinValue, 2));
			Assert.AreEqual("", "é€".sub(2, int.MinValue));
		}

		[TestMethod]
		public void CharDecodesWholeSequencesAndPreservesInvalidBytes()
		{
			Assert.AreEqual("é\udc80", LuaLibraryString.@char(195, 169, 128));
			TestCode("return string.char(195, 169, 128)", "é\udc80");
		}

		[TestMethod]
		public void ReverseOperatesOnIndividualBytes()
		{
			Assert.AreEqual("\udca9\udcc3", "é".reverse());
			Assert.AreEqual("é", "\udca9\udcc3".reverse());
		}

		[TestMethod]
		public void RepeatCanCompleteSequencesAcrossBoundaries()
		{
			Assert.AreEqual("\udca9é\udcc3", "\udca9\udcc3".rep(2));
			Assert.AreEqual("é\udcc3", "\udcc3".rep(2, "\udca9"));
			Assert.AreEqual("", "é".rep(-1));
		}

		[TestMethod]
		public void CaseConversionOnlyChangesAsciiLetters()
		{
			Assert.AreEqual("aéÉi\udcff", "AéÉI\udcff".lower());
			Assert.AreEqual("AéÉI\udcff", "aéÉi\udcff".upper());
		}

		[TestMethod]
		public void StringExtremaCompareUtf8ByteOrder()
			=> TestCode("return math.min('\ue000','\U00010000'), math.max('\ue000','\U00010000')", "\ue000", "\U00010000");

		[TestMethod]
		public void StringFormatPadsAndTruncatesByByte()
		{
			Assert.AreEqual(" é|é  |\udce2\udc82", "%3s|%-4.2s|%.2s".format("é", "éx", "€"));
			Assert.AreEqual("é|\udcff|é", "%c%c|%c|%.1s%s".format(195, 169, -1, "é", "\udca9"));
		}

		[TestMethod]
		public void PackedStringFieldsUseByteLengthsAndAlignment()
		{
			const string format = ">!4 c2 s1 z I4";
			const string data = "é\u0003€é\udcff\0\0\0\0\0\0\u0001";
			Assert.AreEqual(data, format.pack("é", "€", "é\udcff", 1));
			TestResult(format.unpack(data), "é", "€", "é\udcff", 1, 17);
		}

		[TestMethod]
		public void PackedFieldsCanSplitUtf8AndStartInsideACharacter()
		{
			Assert.AreEqual("é", "BB".pack(195, 169));
			TestResult("c1c1".unpack("é"), "\udcc3", "\udca9", 3);
			TestResult("B".unpack("é€", -2), 130, 5);
		}

		[TestMethod]
		public void PackRejectsOversizedStringsByByteCount()
		{
			Assert.ThrowsExactly<LuaRuntimeException>(() => "c1".pack("é"));
			Assert.ThrowsExactly<LuaRuntimeException>(() => "s1".pack(new string('é', 128)));
		}

		[TestMethod]
		public void ByteOperationsRejectMalformedClrText()
		{
			Assert.ThrowsExactly<EncoderFallbackException>(() => "\ud800".reverse());
			Assert.ThrowsExactly<EncoderFallbackException>(() => "c1".pack("\udc7f"));
		}
	}
}
