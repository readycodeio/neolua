using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class IntegerOrderingTests : TestHelper
	{
		[TestMethod]
		public void UnsignedOrderUsesTheSignBit()
			=> TestCode("return math.ult(2,-1), math.ult(-1,2), math.ult(-2,-1), math.ult(-1,-1)",
				true, false, true, false);

		[TestMethod]
		[DataRow("9007199254740993", "9007199254740992.0")]
		[DataRow("-9007199254740992", "-9007199254740994.0")]
		[DataRow("0", "-0.5")]
		[DataRow("1", "0.5")]
		public void FloatComparesBelowIntegerInBothOrders(string integer, string number)
		{
			TestCode($"""
				local function compare(i, f)
					return i > f, f < i, i >= f, f <= i, i < f, f > i, i <= f, f >= i
				end
				return compare({integer}, {number})
				""", true, true, true, true, false, false, false, false);
		}

		[TestMethod]
		public void RoundedMaximumAndNanStayDistinct()
		{
			TestCode("""
				local i, f = 9223372036854775807, 2.0^63
				local n = 0/0
				return i < f, i <= f, f > i, f >= i, n >= i, i <= n, n < i, i > n
				""", true, true, true, true, false, false, false, false);
		}

		[TestMethod]
		public void TypedOperandsRunOnceLeftToRight()
		{
			TestCode("""
				local calls = ""
				local function f() : double calls = calls .. "f" return 9007199254740992.0 end
				local function i() : long calls = calls .. "i" return 9007199254740993 end
				return f() < i(), calls
				""", true, "fi");
		}
	}
}
