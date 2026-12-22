using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class ConcatLimitTests : TestHelper
	{
		[TestMethod]
		public void ConcatIncludesTheMaximumSignedIndex()
		{
			TestCode("""
				local hi = math.maxinteger
				local t = {[hi] = "alo", [hi - 1] = "y", [-1] = "narrow"}
				return table.concat(t, "x", hi, hi), table.concat(t, "-", hi - 1, hi), table.concat(t, "", hi, math.mininteger)
				""", "alo", "y-alo", "");
		}

		[TestMethod]
		public void MinimumSignedKeysDoNotAliasZeroOrOne()
		{
			TestCode("""
				local lo = math.mininteger
				local t = {[lo] = "min", [lo + 1] = "next", [0] = "zero", [1] = "one"}
				return t[lo], t[lo + 1], t[0], t[1], table.concat(t, "-", lo, lo + 1)
				""", "min", "next", "zero", "one", "min-next");
		}

		[TestMethod]
		public void ConcatCrossesTheInt32Boundary()
		{
			TestCode("""
				local t = {[2147483647] = "a", [2147483648] = "b", [2147483649] = "c"}
				return table.concat(t, "-", 2147483647, 2147483649), table.concat(t, "-", 2147483648, 2147483649)
				""", "a-b-c", "b-c");
		}

		[TestMethod]
		public void ConcatSortsNegativeAndPositiveIndicesTogether()
		{
			TestCode("""
				local t = {[1] = "one", [0] = "zero", [-1] = "minus"}
				return table.concat(t, "-", -1, 1)
				""", "minus-zero-one");
		}
	}
}
