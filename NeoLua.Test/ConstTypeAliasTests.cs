using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ConstTypeAliasTests : TestHelper
	{
		[TestMethod]
		[DataRow("const SB typeof System.Text.StringBuilder")]
		[DataRow("local SB <const> = clr.System.Text.StringBuilder; SB = nil")]
		[DataRow("local SB <const> = clr.System.Text.StringBuilder; function SB() end")]
		[DataRow("local SB <const> = clr.System.Text.StringBuilder; return SB:MissingMethod(1)")]
		[DataRow("local SB <const> = clr.System.Text.StringBuilder; local SB = {}; local b : SB")]
		[DataRow("local SB = clr.System.Text.StringBuilder; local b : SB")]
		public void InvalidAliasUsageIsRejectedAtCompileTime(string code)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "alias.lua", null));
		}

		[TestMethod]
		[DataRow(false)]
		[DataRow(true)]
		public void AliasesWorkInDeclarationsCastsAndClosures(bool debug)
		{
			using var lua = new Lua();
			var chunk = lua.CompileChunk("""
				local SB <const> = clr.System.Text.StringBuilder
				local function build(arg : SB)
					local b : SB = cast(SB, arg)
					return b:Append('c'):ToString()
				end
				return build(SB('ab'))
				""", "alias.lua", debug ? ExceptionCompileOptions : null);
			TestResult(lua.CreateEnvironment().DoChunk(chunk), "abc");
		}

		[TestMethod]
		public void GenericAndArrayAliasesCanUseOtherAliases()
			=> TestCode("""
				local Str <const>, N <const> = clr.System.String, clr.System.Int32
				local Map <const> = clr.System.Collections.Generic.Dictionary[Str, N]
				local Vec <const> = N[]
				local m : Map = Map()
				local v : Vec = N[2]
				m:Add('a', 7)
				v[0] = m['a']
				return v[0]
				""", 7);

		[TestMethod]
		[DataRow("clr.System.Void[]")]
		[DataRow("clr.System.Span[clr.System.Int32][]")]
		public void InvalidArrayTypesFailInsidePcall(string array)
			=> TestCode($$"""
				local ok, err = pcall(function()
					local p <const> = {{array}}
					return p
				end)
				return ok, type(err)
				""", false, "string");

		[TestMethod]
		public void TypedCloseLocalsUseTypeAliases()
			=> TestCode("""
				local Stream <const> = clr.System.IO.MemoryStream
				local a, b
				do
					local first : Stream <close> = Stream()
					local second : Stream <close> = Stream()
					a, b = first, second
					assert(a.CanRead and b.CanRead)
				end
				return a.CanRead, b.CanRead
				""", false, false);

		[TestMethod]
		public void TypeAliasIsStillAValue()
			=> TestCode("""
				local SB <const> = clr.System.Text.StringBuilder
				local saved = SB
				local SB = 2
				return saved('ab').Length, SB
				""", 2, 2);

		private static int calls;
		public static int Counted => ++calls;
		private sealed class Hidden { }

		[TestMethod]
		public void PrivateNestedTypesStayInaccessible()
			=> TestCode("""
				local T <const> = clr.LuaDLR.Test.ConstTypeAliasTests.Hidden
				return T == nil
				""", true);

		[TestMethod]
		public void StaticGetterAndCallsRunAtExecution()
		{
			using var lua = new Lua();
			calls = 0;
			var chunk = lua.CompileChunk("""
				local T <const> = clr.LuaDLR.Test.ConstTypeAliasTests
				local count <const> = T.Counted
				local text <const> = clr.System.Text.StringBuilder('abc')
				text:Append('d')
				return count, text.Length
				""", "alias.lua", null);
			Assert.AreEqual(0, calls);
			var env = lua.CreateEnvironment();
			TestResult(env.DoChunk(chunk), 1, 4);
			TestResult(env.DoChunk(chunk), 2, 4);
		}

		[TestMethod]
		public void ClrDisabledAndSandboxedAccessUseRuntimeValues()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var disabled = lua.CompileChunk("""
				local clr = {System = {String = 'local'}}
				local T <const> = clr.System.String
				return T
				""", "disabled.lua", new LuaCompileOptions { ClrEnabled = false });
			TestResult(env.DoChunk(disabled), "local");
			var sandbox = new LuaCompileOptions { DynamicSandbox = o => o is LuaType t && t.Type == typeof(string) ? "filtered" : o };
			var filtered = lua.CompileChunk("local T <const> = clr.System.String; return T", "sandbox.lua", sandbox);
			TestResult(env.DoChunk(filtered), "filtered");
		}
	}
}
