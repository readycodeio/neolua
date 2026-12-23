using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ByteStringTests : TestHelper
	{
		[TestMethod]
		public void OrdinalComparisonsIncludeEmbeddedZeros()
		{
			TestCode("""
				local function compare(a,b) return a < b, a <= b, a > b, a >= b, a == b end
				return "Z" < "a", "a" < "a\0", compare("a\0b", "ab")
				""", true, true, true, true, false, false, false);
		}

		[TestMethod]
		public void PlainFindUsesTheEntireNeedle()
			=> TestCode("""return string.find("ab\0b","\0b",1,true)""", 3, 4);

		[TestMethod]
		public void PlainFindMissReturnsOneNil()
			=> TestCode("""return string.find("a\0b","ab",1,true)""", (object)null);

		[TestMethod]
		public void PlainFindPastTheEndReturnsOneNil()
			=> TestCode("""return string.find("a","\0",3,true)""", (object)null);

		[TestMethod]
		public void PlainEmptyNeedleMatchesAtEnd()
			=> TestCode("""return string.find("abc","",4,true)""", 4, 3);

		[TestMethod]
		public void CharChecksBeforeNarrowing()
		{
			TestCode("""
				local f = string.char
				return pcall(f, 0, 255, 0x100000041, -1)
				""", false, "bad argument #3 to 'string.char' (value out of range)");
		}

		[TestMethod]
		public void CharRejectsFractionalNumbersAndNils()
		{
			TestCode("""
				local ok,e = pcall(string.char,"2.5")
				return ok,e,pcall(string.char,1,nil)
				""", false, "bad argument #1 to 'string.char' (number has no integer representation)",
				false, "bad argument #2 to 'string.char' (number expected, got nil)");
		}

		[TestMethod]
		public void CharExpandsByteResults()
			=> TestCode("""return string.char("65",string.byte("\0\255",1,2))""", "A\0\udcff");

		[TestMethod]
		public void ClrCharKeepsItsTypedSignatureAndChecksTheRange()
		{
			Assert.AreEqual("\0\udcff", LuaLibraryString.@char(new[] { 0, 255 }));
			Assert.ThrowsExactly<LuaRuntimeException>(() => LuaLibraryString.@char(256));
		}
	}
}
