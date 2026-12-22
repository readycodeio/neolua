using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class PowerTests : TestHelper
	{
		[TestMethod]
		[DataRow("2^-3", 0.125)]
		[DataRow("2^- -3", 8.0)]
		[DataRow("2^#'abc'", 8.0)]
		[DataRow("2^-2^2", 0.0625)]
		[DataRow("2^(-2)^2", 16.0)]
		[DataRow("2^3^2", 512.0)]
		[DataRow("-2^2", -4.0)]
		[DataRow("(-2)^2", 4.0)]
		[DataRow("1 + 8 * 2^-2 * 3", 7.0)]
		public void PowerAndUnaryPrecedence(string expression, double expected)
			=> TestExpr(expression, expected);
	}
}
