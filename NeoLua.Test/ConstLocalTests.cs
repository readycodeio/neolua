using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ConstLocalTests : TestHelper
	{
		[TestMethod]
		[DataRow("local x <const> = 1; x = 2")]
		[DataRow("local x <const>; local function f() return function() x = nil end end")]
		[DataRow("local x <const> = nil; function x() end")]
		[DataRow("local a, x <const> = 0, 1; a, x = 2, 3")]
		[DataRow("local x <const>, y <close> = 0, nil; x = 1")]
		public void RebindingIsRejectedAtCompileTime(string code)
		{
			using var lua = new Lua();
			var error = Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "const.lua", null));
			StringAssert.Contains(error.Message, "const variable 'x'");
		}

		[TestMethod]
		[DataRow("const x = 42")]
		[DataRow("const x : int = 42")]
		[DataRow("const x other System.String")]
		public void InvalidConstStatementsAreRejected(string code)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "const.lua", null));
		}

		[TestMethod]
		public void InitializersRunOncePerCallAndMixWithClose()
			=> TestCode("""
				local calls, closed = 0, 0
				local function values()
					calls = calls + 1
					local resource = setmetatable({}, {__close = function() closed = closed + 1 end})
					return calls, resource, 2, 3
				end
				local function run()
					local x <const>, r <close>, y <const>, z = values()
					z = z + 1
					return x + y + z
				end
				local missing <const>
				return run(), run(), calls, closed, missing
				""", 7, 8, 2, 2, null);

		[TestMethod]
		public void TableFieldsAndMethodsStayWritable()
			=> TestCode("""
				local box <const> = {value = 2}
				box.value = box.value + 3
				box[1] = 4
				function box:sum() return self.value + self[1] end
				return box:sum()
				""", 9);

		[TestMethod]
		public void ShadowsDoNotChangeCapturedBinding()
			=> TestCode("""
				local x <const> = 1
				local function original() return x end
				local x = x + 1
				x = x + 1
				local y <const> = 4
				local function y() return x end
				return original(), y()
				""", 1, 3);

		[TestMethod]
		public void ConstIsNotAKeyword()
			=> Assert.IsFalse(LuaLexer.IsKeyWord("const"));

		[TestMethod]
		public void ConstIsAnOrdinaryIdentifierOutsideTypeAliases()
			=> TestCode("""
				const SB typeof System.Text.StringBuilder
				const = 2
				local const = {const = const}
				function const.add(const) return const + 1 end
				const.const = const.add(const.const)
				return const.const, SB('abc').Length
				""", 3, 3);
	}
}
