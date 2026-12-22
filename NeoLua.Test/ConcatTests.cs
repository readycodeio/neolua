using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ConcatTests : TestHelper
	{
		[TestMethod]
		public void InvalidArgumentsAreCheckedBeforeClrConversion()
		{
			TestCode("""
				local f = table.concat
				local function message(...) local ok,e = pcall(f,...); assert(not ok); return e end
				return message(3), message(), message(nil), message({},true), message({},"",1,2.5)
				""",
				"bad argument #1 to 'table.concat' (table expected, got number)",
				"bad argument #1 to 'table.concat' (table expected, got no value)",
				"bad argument #1 to 'table.concat' (table expected, got nil)",
				"bad argument #2 to 'table.concat' (string expected, got boolean)",
				"bad argument #4 to 'table.concat' (number has no integer representation)");
		}

		[TestMethod]
		public void MissingElementsStopTheRange()
		{
			TestCode("""
				local t = {1, 2, 3, [8] = 8}
				return pcall(table.concat, t, " + ", 2, 8)
				""", false, "invalid value (nil) at index 4 in table for 'concat'");
		}

		[TestMethod]
		public void OnlyNumbersAndStringsAreJoined()
		{
			TestCode("""
				local calls = 0
				local x = setmetatable({}, {__tostring=function() calls = calls + 1; return "x" end})
				local ok,e = pcall(table.concat, {1, x})
				return ok,e,calls,table.concat({1.0,2,"",3.25}, 4)
				""", false, "invalid value (table) at index 2 in table for 'concat'", 0, "1.042443.25");
		}

		[TestMethod]
		public void LengthPrecedesLookupsEvenWithExplicitEnd()
		{
			TestCode("""
				local seen = ""
				local t = setmetatable({[0]="zero"}, {
					__len=function() seen = seen .. "L"; return 0 end,
					__index=function(_,k) seen = seen .. k; return k end
				})
				return table.concat(t, "/", -1, 1), seen
				""", "-1/zero/1", "L-11");
		}

		[TestMethod]
		public void LengthReceivesBothOperandsAndUsesOnlyFirstResult()
		{
			TestCode("""
				local t = setmetatable({"a","b"}, {
					__len=function(a,b) assert(rawequal(a,b)); return "1",2 end
				})
				return table.concat(t)
				""", "a");
		}

		[TestMethod]
		public void InvalidLengthHandlerFailsBeforeSeparatorValidation()
		{
			TestCode("""
				local t = setmetatable({}, {__len=false})
				return pcall(table.concat, t, false)
				""", false, "attempt to call a boolean value");
		}

		[TestMethod]
		public void ExactSignedIndicesAreUsedForLengthsAndErrors()
		{
			TestCode("""
				local hi = math.maxinteger
				local t = setmetatable({[hi]="x"}, {__len=function() return hi end})
				return table.concat(t, "", hi), pcall(table.concat, t, "", math.mininteger, hi)
				""", "x", false, "invalid value (nil) at index -9223372036854775808 in table for 'concat'");
		}

		[TestMethod]
		public void ClrOverloadsKeepTheirSignaturesAndValidateElements()
		{
			var t = new LuaTable { [1] = "one", [long.MaxValue] = "last" };
			Assert.AreEqual("one", LuaTable.concat(t));
			Assert.AreEqual("last", LuaTable.concat(t, "", long.MaxValue, long.MaxValue));
			Assert.ThrowsExactly<LuaRuntimeException>(() => LuaTable.concat(t, "", 1, 2));
		}
	}
}
