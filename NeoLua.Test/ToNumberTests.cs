using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ToNumberTests : TestHelper
	{
		[TestMethod]
		[DataRow("'fFfa', 15")]
		[DataRow("'099', 8")]
		[DataRow(@"'1\0', 2")]
		[DataRow("'', 8")]
		[DataRow("'  ', 9")]
		[DataRow("'0xf', 10")]
		[DataRow("'inf'")]
		[DataRow("' INF '")]
		[DataRow("'Nan'")]
		[DataRow("'nan'")]
		[DataRow("'  '")]
		[DataRow("''")]
		[DataRow("'1  a'")]
		[DataRow("'1  a', 2")]
		[DataRow(@"'1\0'")]
		[DataRow(@"'1 \0'")]
		[DataRow(@"'1\0 '")]
		[DataRow("'e1'")]
		[DataRow("'e  1'")]
		[DataRow("' 3.4.5 '")]
		[DataRow("nil")]
		[DataRow("true")]
		[DataRow("false")]
		[DataRow("{}")]
		public void InvalidConversionReturnsOneNil(string arguments)
		{
			TestCode($"return tonumber({arguments})", (object)null);
		}

		[TestMethod]
		public void ForwardedCallsPreserveOneNilAtTheSameCallSite()
		{
			TestCode("""
				local convert = tonumber
				local function count(...) return select("#", ...), ... end
				local function check(x) return count(convert(x)) end
				local a, b = check("42")
				local c, d = check("bad")
				local e, f = check("17")
				return a, b, c, d, e, f, convert("099", 8)
				""", 1, 42, 1, null, 1, 17, null);
		}

		[TestMethod]
		public void FailedConversionDiffersFromNoReturn()
		{
			TestCode("""
				local function none() end
				return select("#", none()), select("#", nil), select("#", tonumber("bad")),
				       select("#", "start", tonumber("bad")), tonumber("bad")
				""", 0, 1, 1, 2, null);
		}

		[TestMethod]
		public void SuccessfulConversionsStayNumeric()
		{
			TestCode("return tonumber(12), tonumber('ff', 16), tonumber('2.5')", 12, 255, 2.5);
		}

		[TestMethod]
		public void ClrCallKeepsExistingScalarContract()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment<LuaGlobal>();
			Assert.IsNull(env.LuaToNumber("bad"));
			Assert.AreEqual(42, env.LuaToNumber("42"));
			Assert.AreEqual(1, env.LuaToNumber(true));
			Assert.AreEqual(0, env.LuaToNumber(false));
		}
	}
}
