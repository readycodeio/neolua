using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaUnicodeEscapeTests : TestHelper
	{
		[TestMethod]
		public void QuotedEscapesPreserveTextAndAdjacentBinaryBytes()
		{
			TestCode("""
				return '\xff\u{0000000000e9}\u{20Ac}\u{1F600}\128', "a\u{0}b",
					"\u{10ffff}", [[\u{41}]], "\\u{41}"
				""", "\udcffé€😀\udc80", "a\0b", "\U0010ffff", @"\u{41}", @"\u{41}");
		}

		[TestMethod]
		public void EscapesUseLuaByteSequencesAtEveryEncodingBoundary()
		{
			TestCode("""
				return "\u{0}\u{7F}" == "\x00\x7f",
					"\u{80}\u{7ff}" == "\xc2\x80\xdf\xbf",
					"\u{800}\u{FFFF}" == "\xe0\xa0\x80\xef\xbf\xbf",
					"\u{D800}\u{DFFF}" == "\xed\xa0\x80\xed\xbf\xbf",
					"\u{10000}\u{1FFFFF}" == "\xf0\x90\x80\x80\xf7\xbf\xbf\xbf",
					"\u{200000}\u{3FFFFFF}" == "\xf8\x88\x80\x80\x80\xfb\xbf\xbf\xbf\xbf",
					"\u{4000000}\u{7FFFFFFF}" == "\xfc\x84\x80\x80\x80\x80\xfd\xbf\xbf\xbf\xbf\xbf"
				""", true, true, true, true, true, true, true);
		}

		[TestMethod]
		public void LoadParsesEscapesInGeneratedSource()
		{
			TestCode("""
				local f = assert(load([[return '\u{41}\u{110000}']]))
				return f() == "A\xf4\x90\x80\x80"
				""", true);
		}

		[TestMethod]
		[DataRow(@"\u41", "missing '{'")]
		[DataRow(@"\u{}", "hexadecimal digit expected")]
		[DataRow(@"\u{41", "missing '}'")]
		[DataRow(@"\u{4g}", "missing '}'")]
		[DataRow(@"\u{ 41}", "hexadecimal digit expected")]
		[DataRow(@"\u{80000000}", "UTF-8 value too large")]
		[DataRow(@"\u{100000041}", "UTF-8 value too large")]
		public void MalformedOrOversizedEscapesAreRejected(string escape, string diagnostic)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk($"return '{escape}'", "test.lua", null));
			StringAssert.Contains(error.Message, diagnostic);
		}

		[TestMethod]
		public void LoadReturnsNilAndTheEscapeDiagnostic()
		{
			TestCode("""
				local f, err = load([[return '\u{80000000}']])
				return f == nil, string.find(err, "UTF-8 value too large", 1, true) ~= nil
				""", true, true);
		}
	}
}
