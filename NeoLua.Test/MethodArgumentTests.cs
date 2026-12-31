using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class MethodArgumentTests : TestHelper
	{
		[TestMethod]
		[DataRow("return t:read")]
		[DataRow("local f = t:read")]
		[DataRow("t:read")]
		[DataRow("return t:read.field")]
		[DataRow("return t:read, 42")]
		[DataRow("local sb = clr.System.Text.StringBuilder('abc') return sb:ToString")]
		public void ColonCallsRequireArguments(string code)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "method.lua", null));
			StringAssert.Contains(error.Message, "function arguments expected");
		}

		[TestMethod]
		public void StringAndTableArgumentsDoNotNeedParentheses()
			=> TestCode("""
				local t = { value = 'default' }
				function t:read(arg) return arg or self.value end
				local read = t.read
				local function f(arg) return arg end
				return t:read(), t:read 'a', t:read {id=2}.id, read(t), f 'b', f {id=3}.id
				""", "default", "a", 2, "default", "b", 3);

		[TestMethod]
		public void DirectMethodAssignmentStillSuppliesSelf()
			=> TestCode("""
				local t = { n = 2 }
				t:add = function(self, x) return self.n + x end
				return t:add(4)
				""", 6);

		[TestMethod]
		public void DotRetrievesUnboundClrMethod()
			=> TestCode("""
				local sb = clr.System.Text.StringBuilder('abc')
				local append = sb.Append
				append(sb, 'd')
				return sb:ToString()
				""", "abcd");
	}
}
