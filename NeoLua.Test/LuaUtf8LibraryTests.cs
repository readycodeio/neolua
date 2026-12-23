using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaUtf8LibraryTests : TestHelper
	{
		[TestMethod]
		public void ModuleAndAliasesPreserveIdentityAndArgumentLists()
			=> TestCode("""
				local f = utf8.char
				local function args() return "0x41", 0, 0x20ac, 0x1f600 end
				return type(utf8), type(f), require('utf8') == utf8, package.loaded.utf8 == utf8,
					f(), f(args()), utf8.len(123), utf8.codepoint("A€😀", "1", -1)
				""", "table", "function", true, true, "", "A\0€😀", 3, 65, 0x20ac, 0x1f600);

		[TestMethod]
		public void PatternMatchesNullAndExtendedSequencesAsRawBytes()
			=> TestCode("""
				local s = "\0é😀\253\191\191\191\191\191"
				local i = string.gmatch(s, utf8.charpattern)
				return i(), i(), i(), i(), string.byte(utf8.charpattern, 1, -1)
				""", "\0", "é", "😀", "\udcfd\udcbf\udcbf\udcbf\udcbf\udcbf",
				91, 0, 45, 127, 194, 45, 253, 93, 91, 128, 45, 191, 93, 42);

		[TestMethod]
		public void StrictLengthStopsAtTheFirstInvalidLeadByte()
			=> TestCode("""
				local s = "aé\255b"
				local n, i = utf8.len(s, -3)
				return utf8.len(s, 1, 2), utf8.len(s, 6), utf8.len(s, 1, math.mininteger),
					n, i, utf8.len(s)
				""", 2, 0, 0, null, 3, null, 4);

		[TestMethod]
		public void CodepointIncludesCharactersStartingAtTheLastByteInRange()
			=> TestCode("""
				local s = "aé😀b"
				return utf8.codepoint(s, -5), utf8.codepoint(s, 2, 4)
				""", 0x1f600, 0xe9, 0x1f600);

		[TestMethod]
		public void ReversedCodepointRangeReturnsNoResults()
			=> TestCode("return utf8.codepoint('x', math.maxinteger, 1)");

		[TestMethod]
		public void LaxModeAllowsSurrogatesAndAllSixByteValues()
			=> TestCode("""
				local s = utf8.char(0xd800, 0xdfff, 0x110000, 0x1fffff, 0x200000, 0x3ffffff, 0x4000000, 0x7fffffff)
				local n, i = utf8.len(s)
				return n, i, utf8.len(s, nil, nil, 0), utf8.codepoint(s, nil, -1, true)
				""", null, 1, 8, 0xd800, 0xdfff, 0x110000, 0x1fffff, 0x200000, 0x3ffffff, 0x4000000, int.MaxValue);

		[TestMethod]
		[DataRow(@"\128")]
		[DataRow(@"\192\128")]
		[DataRow(@"\224\159\191")]
		[DataRow(@"\240\143\191\191")]
		[DataRow(@"\248\135\191\191\191")]
		[DataRow(@"\252\131\191\191\191\191")]
		[DataRow(@"\254\191\191\191\191\191\191")]
		[DataRow(@"\226\130")]
		[DataRow(@"\226\0\172")]
		public void LaxStillRejectsMalformedSequences(string bytes)
			=> TestCode($$"""
				local s = "é{{bytes}}"
				local n, i = utf8.len(s, nil, nil, true)
				return n, i, pcall(utf8.codepoint, s, 3, nil, true)
				""", null, 3, false, "invalid UTF-8 code");

		[TestMethod]
		public void OffsetWalksByteBoundariesIncludingTheEndSentinel()
			=> TestCode("""
				local s = "aé😀"
				return utf8.offset(s, 0, -2), utf8.offset(s, -2), utf8.offset(s, -1, 4),
					utf8.offset(s, 3), utf8.offset(s, 4), utf8.offset(s, 0, 8),
					utf8.offset(s, math.maxinteger), utf8.offset(s, math.mininteger),
					utf8.offset("\255\128b", 2), utf8.offset("", 1), utf8.offset("", -1)
				""", 4, 2, 2, 4, 8, 8, null, null, 3, 1, null);

		[TestMethod]
		public void CodesYieldsBytePositionsAndChecksContinuationBeforeReturning()
			=> TestCode("""
				local trace = ""
				for i, c in utf8.codes("é\0😀") do trace = trace .. i .. "=" .. c .. "," end
				local iter, s, n = utf8.codes("a\128")
				return trace, s, n, pcall(iter, s, n)
				""", "1=233,3=0,4=128512,", "a\udc80", 0, false, "invalid UTF-8 code");

		[TestMethod]
		public void CodesUsesTheSuppliedStateAndCoercesTheControlVariable()
			=> TestCode("""
				local iter = utf8.codes("", true)
				local s = "é\237\160\128"
				local i, c = iter(s, "1")
				return i, c, iter(s, false), iter(s, 1.5), select("#", iter(s, -1)), iter(s, 5)
				""", 3, 0xd800, 1, 1, 0);

		[TestMethod]
		public void IteratorArgumentErrorsReferToTheIterator()
			=> TestCode("""
				local iter = utf8.codes("")
				return pcall(iter, false)
				""", false, "bad argument #1 to '?' (string expected, got boolean)");

		[TestMethod]
		public void StrictIteratorChecksInvalidCodepointsOnlyWhenReached()
			=> TestCode("""
				local iter, s, n = utf8.codes("a\244\144\128\128")
				local i, c = iter(s, n)
				return i, c, pcall(iter, s, i)
				""", 1, 97, false, "invalid UTF-8 code");

		[TestMethod]
		[DataRow("len", "string expected, got no value")]
		[DataRow("char, nil", "number expected, got nil")]
		[DataRow("char, 65, -1", "#2 to 'utf8.char' (value out of range)")]
		[DataRow("char, 2147483648", "value out of range")]
		[DataRow("char, 1.5", "number has no integer representation")]
		[DataRow("len, false", "string expected, got boolean")]
		[DataRow("len, 'a', 0", "initial position out of bounds")]
		[DataRow("len, 'a', nil, 2", "final position out of bounds")]
		[DataRow("offset, 'é', 1, 2", "initial position is a continuation byte")]
		[DataRow("offset, 'a', -1, -2", "position out of bounds")]
		[DataRow("offset, 'a'", "number expected, got no value")]
		[DataRow("codepoint, ''", "#3 to 'utf8.codepoint' (out of bounds)")]
		[DataRow("codepoint, 'a', -2", "#2 to 'utf8.codepoint' (out of bounds)")]
		[DataRow("codepoint, 'é', 2", "invalid UTF-8 code")]
		[DataRow(@"codes, '\128', true", "#1 to 'utf8.codes' (invalid UTF-8 code)")]
		[DataRow("codepoint, string.rep('a', 1000000), 1, -1", "string slice too long")]
		public void InvalidArgumentsRaiseLuaErrors(string call, string reason)
			=> TestCode($"local ok, err = pcall(utf8.{call}) return ok, string.find(err, \"{reason}\", 1, true) ~= nil",
				false, true);
	}
}
