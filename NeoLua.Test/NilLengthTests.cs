using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class NilLengthTests : TestHelper
	{
		[TestMethod]
		[DataRow("local function len(t) return #t end return pcall(len, nil)")]
		[DataRow("return pcall(function() return #nil end)")]
		[DataRow("return pcall(function() return #(function() return nil, 'x' end)() end)")]
		public void LengthOfNilRaisesAtRuntime(string code)
			=> TestCode(code, false, "attempt to get length of a nil value");

		[TestMethod]
		[DataRow("pcall(rawlen, nil)", "nil")]
		[DataRow("pcall(rawlen)", "no value")]
		public void RawLengthRejectsNilAndMissingArguments(string expression, string actual)
			=> TestExpr(expression, false, $"bad argument #1 to 'rawlen' (table or string expected, got {actual})");

		[TestMethod]
		public void RawLengthIgnoresMetamethodsAndTreatsClrArraysAsOneArgument()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["items"] = new object[] { null, "x" };
			TestResult(env.DoChunk("""
				local t = setmetatable({1, 2}, {__len = function() return 42 end})
				return #t, rawlen(t), rawlen(items)
				""", "length.lua"), 42, 2, 2);
		}

		[TestMethod]
		public void ClrLengthHelpersKeepTheirNullDefault()
		{
			Assert.AreEqual(0, Lua.RtLength(null));
			Assert.AreEqual(0, LuaGlobal.LuaRawLen(null));
		}
	}
}
