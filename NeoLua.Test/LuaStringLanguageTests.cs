using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaStringLanguageTests : TestHelper
	{
		[TestMethod]
		public void NumericEscapesAndSourceTextShareKeys()
		{
			TestCode("""
				local t = {["é"] = "acute", ["\255"] = "binary", ["ÿ"] = "text"}
				return t["\195\xa9"], t["\xFF"], t["\xc3\191"], "😀" == "\240\x9F\152\x80",
					"a\128\0é\255", [[é\255]]
				""", "acute", "binary", "text", true, "a\udc80\0é\udcff", @"é\255");
		}

		[TestMethod]
		public void OversizedDecimalEscapeIsRejected()
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk("""return "\256" """, "test.lua", null));
		}

		[TestMethod]
		public void LengthCountsBytes()
		{
			TestCode("""
				local function sizes(s) return #s, rawlen(s) end
				return #"é", #[[😀]], sizes("é\0😀\255")
				""", 2, 4, 8, 8);
		}

		[TestMethod]
		public void TypedAndDynamicOrderingUsesUnsignedBytes()
		{
			TestCode("""
				-- Fullwidth A (U+FF21) sorts before emoji in UTF-8 and after them in UTF-16.
				local function cmp(a,b) return a < b, a <= b, b > a, b >= a, a == b end
				return "Ａ" < "😀", "\x80" < "é", "\xFF" > "😀", cmp("Ａ", "😀")
				""", true, true, true, true, true, true, true, false);
		}

		[TestMethod]
		public void DefaultSortUsesLuaOrdering()
		{
			TestCode("""
				local t = {"😀", "Ａ", "a", "Z"}
				table.sort(t)
				return table.concat(t)
				""", "ZaＡ😀");
		}

		[TestMethod]
		public void CompiledJoinsRestoreSplitCharacters()
		{
			TestCode("""
				return "\195" .. "\169", "\240" .. "\159" .. "\152" .. "\128"
				""", "é", "😀");
		}

		[TestMethod]
		public void DynamicJoinsRestoreSplitCharacters()
		{
			TestCode("""
				local function join(a,b,c,d) return a .. b, a .. b .. c .. d end
				return join("\195", "\169", "\195", "\169")
				""", "é", "éé");
		}

		[TestMethod]
		public void TableJoinRestoresCharactersAcrossSeparators()
			=> TestCode("""return table.concat({"\240","\128"}, "\159\152")""", "😀");

		[TestMethod]
		public void HostStringsKeepTheirIdentityWithoutEncoding()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			foreach (var text in new[] { "é😀", "\udcff", "\ud800" })
			{
				env["value"] = text;
				var result = env.DoChunk("local s : string = value return s", "test.lua");
				Assert.AreSame(text, result[0]);
			}
		}
	}
}
