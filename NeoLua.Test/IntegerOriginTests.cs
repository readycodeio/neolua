using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class IntegerOriginTests : TestHelper
	{
		[TestMethod]
		public void PatternCaptureCallbacksReceiveLuaPositions()
			=> TestCode(@"local v
				string.gsub('a','()a()',function(i,j) v=i/j return '' end)
				for i,j in string.gmatch('a','()a()') do return i/j, v end", 0.5, 0.5);

		[TestMethod]
		public void UnpackedIntegersRemainLuaValuesInBothCallForms()
			=> TestCode(@"local data = string.pack('j',2147483648)
				local x = ('j'):unpack(data)
				local y = string.unpack('j',data)
				return x/x, y/y", 1.0, 1.0);
		[TestMethod]
		public void ClrMathHelpersReturnPrimitiveValues()
		{
			Assert.AreEqual(3, LuaLibraryMath.tointeger(3.0));
			TestResult(LuaLibraryMath.modf(3.5), 3, 0.5);
		}

		[TestMethod]
		public void MathLibraryProducesLuaIntegers()
			=> TestCode(@"local n = math.random(1,1)
				local _, e = math.frexp(4)
				local m = math.modf(3.5)
				return n/n, e/e, m/m", 1.0, 1.0, 1.0);

		[TestMethod]
		public void LuaByteOffsetsAcceptTheEntireIntegerRange()
			=> TestCode(@"local s, a, b = 'abc', math.mininteger, math.maxinteger
				local slice = string.sub
				return s:sub(a,b), slice(s,b), s:byte(a,b)", "abc", "", 97, 98, 99);
		[TestMethod]
		[DataRow("#'x'")]
		[DataRow("rawlen('x')")]
		[DataRow("string.len('x')")]
		[DataRow("('x'):len()")]
		[DataRow("string.byte('A',1)")]
		[DataRow("string.packsize('B')")]
		[DataRow("string.find('x', 'x')")]
		[DataRow("string.unpack('B', 'A')")]
		[DataRow("select('#', 1)")]
		[DataRow("utf8.len('a')")]
		[DataRow("utf8.codepoint('A')")]
		[DataRow("table.pack(42).n")]
		[DataRow("math.tointeger(1.0)")]
		[DataRow("math.maxinteger % 2")]
		public void LibraryIntegersUseLuaDivision(string expression)
			=> TestCode($"local x = {expression} return x / x, math.type(x)", 1.0, "integer");

		[TestMethod]
		public void LuaIntegersAreNotTrackedSnapshots()
		{
			using var lua = new Lua();
			var run = lua.CreateLambda<System.Func<object>>("integer", "return 42");
			Assert.IsFalse(LuaStruct.IsStruct(typeof(LuaInteger)));
			Assert.IsFalse(LuaStruct.IsSnapshot(Lua.BoxInteger(42)));
			Assert.AreEqual(42, run());
		}
		[TestMethod]
		public void LuaArithmeticSurvivesLocalsAndMultipleReturns()
			=> TestCode(@"local function id(...) return ... end
				local x,y = id(2147483647, tonumber('2147483647'))
				return x + 1, y + 1, type(x), math.type(y), rawequal(x, y), tostring(x)",
				2147483648L, 2147483648L, "number", "integer", true, "2147483647");

		[TestMethod]
		public void ClrLongAndLuaIntegerDoNotLoseTheirOrigin()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["wide"] = 7L;
			env["small"] = int.MaxValue;
			TestResult(env.DoChunk(@"local x = 1
				return wide+x, x+wide, small+x, x+small, small+small, x+x", "values.lua"),
				8L, 8L, 2147483648L, 2147483648L, -2, 2);
		}

		[TestMethod]
		public void HostReceivesCompactNumbersFromLua()
			=> TestExpr("0, -2147483648, 2147483648, 0xffffffffffffffff, math.tointeger(42.0)",
				0, int.MinValue, 2147483648L, -1, 42);

		[TestMethod]
		public void NumericLoopVariableUsesLuaArithmetic()
			=> TestCode("for i=1,2 do return i / 2, i + 2147483647 end", 0.5, 2147483648L);
	}
}
