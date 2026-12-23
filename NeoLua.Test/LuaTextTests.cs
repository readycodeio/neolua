using System.Globalization;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class LuaTextTests : TestHelper
	{
		[TestMethod]
		public void ScalarsUseLuaNotationAcrossCultures()
		{
			var saved = CultureInfo.CurrentCulture;
			try
			{
				CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("pl-PL");
				TestCode("""
					return tostring(nil), tostring(true), tostring(false), tostring("a\0b"),
					       tostring(4611686018427387904), tostring(-1203 + 0.0), tostring(-0.0),
					       tostring(1/3), tostring(1e-5), tostring(1e14), tostring(1.0/0.0),
					       tostring(-1.0/0.0), tostring(0/0)
					""", "nil", "true", "false", "a\0b", "4611686018427387904", "-1203.0", "-0.0",
					"0.33333333333333", "1e-05", "1e+14", "inf", "-inf", "-nan");
			}
			finally
			{
				CultureInfo.CurrentCulture = saved;
			}
		}

		[TestMethod]
		public void LiteralConcatenationUsesLuaNumbers()
			=> TestCode("return '' .. 1.0, -0.0 .. '/' .. 1e-5", "1.0", "-0.0/1e-05");

		[TestMethod]
		public void DynamicConcatenationFormatsNumbersAndPreservesMetamethodOperands()
		{
			TestCode("""
				local function join(x) return x .. '!', 'x' .. x .. 'y' end
				local t = setmetatable({}, {__concat=function(a,b) return type(a)..type(b) end})
				return t .. 1.0, 1.0 .. t, join(2.0)
				""", "tablenumber", "numbertable", "2.0!", "x2.0y");
		}

		[TestMethod]
		public void ReferencesHaveStableDistinctLuaIdentities()
		{
			TestCode("""
				local t, u = {}, {}
				local f = function() end
				local co = coroutine.create(f)
				local function kind(x) return string.match(tostring(x), "^(%a+): 0x%x+$") end
				return kind(t), kind(print), kind(f), kind(co), tostring(t) == tostring(t),
				       tostring(t) ~= tostring(u), tostring(print) == tostring(print),
				       tostring(print) ~= tostring(assert), tostring(f) ~= tostring(print)
				""", "table", "function", "function", "thread", true, true, true, true, true);
		}

		[TestMethod]
		[DataRow("string")]
		[DataRow("math")]
		[DataRow("table")]
		[DataRow("os")]
		[DataRow("io")]
		[DataRow("package")]
		[DataRow("debug")]
		[DataRow("bit32")]
		public void BuiltInLibrariesUseTableText(string library)
			=> TestCode($$"""
				local lib = {{library}}
				local id = string.format("%p", lib)
				return tostring(lib) == "table: " .. id, string.format("%s", lib) == "table: " .. id
				""", true, true);

		[TestMethod]
		public void BuiltInFunctionsKeepTheirIdentityAcrossLookups()
			=> TestCode("""
				local id = string.format("%p", string.format)
				return string.format("%p %p", string.format, string.format) == id .. " " .. id,
				       tostring(string.format) == "function: " .. id,
				       tostring(string.format) ~= tostring(string.sub),
				       tostring(math.abs) == tostring(math.abs),
				       tostring(table.insert) == tostring(table.insert),
				       tostring(io.open) == tostring(io.open)
				""", true, true, true, true, true, true);

		[TestMethod]
		public void ToStringRequiresAnArgumentButAcceptsNil()
			=> TestCode("""
				local ok, message = pcall(tostring)
				return ok, message, pcall(tostring, nil)
				""", false, "bad argument #1 to 'tostring' (value expected)", true, "nil");

		[TestMethod]
		public void RawMetafieldsControlTextAndKeepTableIdentity()
		{
			TestCode("""
				local t = {}
				local before = tostring(t)
				local m = setmetatable({__name="widget"}, {__index=function() error("unexpected lookup") end})
				setmetatable(t, m)
				local named = tostring(t)
				m.__tostring = function(self) assert(rawequal(t, self)); return 3.0, false end
				return named == "widget" .. string.sub(before, 6), tostring(t)
				""", true, "3.0");
		}

		[TestMethod]
		[DataRow("{}")]
		[DataRow("nil")]
		[DataRow("false")]
		public void InvalidMetamethodResultRaisesLuaError(string expression)
			=> TestCode("local t = setmetatable({}, {__tostring=function() return " + expression +
				" end}); return pcall(tostring, t)", false, "'__tostring' must return a string");

		[TestMethod]
		public void ConcatenationUsesFirstNumericCallResult()
		{
			TestCode("""
				local function values() return 1.0, 2 end
				return values() .. '!', 'x' .. values() .. 'y'
				""", "1.0!", "x1.0y");
		}

		private sealed class HostValue
		{
			public override string ToString() => "host value";
		}

		[TestMethod]
		public void HostConversionsKeepTheirClrContract()
		{
			Assert.AreEqual("host value", LuaGlobal.LuaToString(new HostValue()));
			Assert.AreEqual("1", Lua.RtConvertValue(1.0, typeof(string)));
			Assert.AreEqual("table", new LuaTable().ToString());
		}

		private sealed class PrintEnvironment(Lua lua) : LuaGlobal(lua)
		{
			public string Output { get; private set; }
			protected override void OnPrint(string text) => Output = text;
		}

		[TestMethod]
		public void PrintUsesLuaTextAndTabSeparators()
		{
			using var lua = new Lua();
			var env = new PrintEnvironment(lua);
			var result = env.DoChunk("""
				local t = setmetatable({}, {__tostring=function() return "custom" end})
				print(1.0, false, t, print, nil)
				return tostring(print)
				""", "print.lua");
			Assert.AreEqual($"1.0\tfalse\tcustom\t{result[0]}\tnil", env.Output);
			env.DoChunk("print(nil)", "print.lua");
			Assert.AreEqual("nil", env.Output);
			env.DoChunk("print()", "print.lua");
			Assert.AreEqual("", env.Output);
		}
	}
}
