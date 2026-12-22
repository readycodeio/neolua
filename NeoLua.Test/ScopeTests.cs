using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ScopeTests : TestHelper
	{
		private sealed class DerivedEnvironment : LuaGlobal
		{
			public bool Notified { get; private set; }

			public DerivedEnvironment(Lua lua) : base(lua) { }

			protected override void OnPropertyChanged(string name) => Notified = true;
			protected override bool OnNewIndex(object key, object value)
			{
				Notified = true;
				return false;
			}
		}

		[TestMethod]
		public void InitializingGlobalsDoesNotInvokeDerivedOverrides()
		{
			using var lua = new Lua();
			var env = new DerivedEnvironment(lua);
			Assert.IsFalse(env.Notified);
			Assert.AreSame(env, env["_G"]);
			TestResult(env.DoChunk("_G = nil; return _G, _ENV", "global.lua"), null, env);
		}

		[TestMethod]
		[DataRow("while i < 2 do", "end")]
		[DataRow("repeat", "until x == 2")]
		[DataRow("for j = 1, 2 do", "end")]
		[DataRow("::again::", "if i < 2 then goto again end")]
		[DataRow("repeat ::again::", "if i < 2 then goto again end until x == 2")]
		[DataRow("do ::again:: if i == 2 then goto done end", "goto again ::done:: end")]
		public void ClosuresCaptureEachIteration(string start, string finish)
			=> TestCode($$"""
				local f = {}
				local i = 0
				{{start}}
					i = i + 1
					local _ENV = {x = i}
					f[i] = function() return x end
				{{finish}}
				return f[1](), f[2]()
				""", 1, 2);

		[TestMethod]
		public void ShadowingKeepsTheOriginalTypedLocalAlive()
			=> TestCode("""
				local x : int = 1
				local function read() return x end
				local x : int = x + 1
				return read(), x
				""", 1, 2);

		[TestMethod]
		public void InnerLabelCanPrecedeOuterLabelWithSameName()
			=> TestCode("""
				local x = 0
				do goto done; x = 3; ::done:: x = x + 1 end
				if x == 1 then goto done end
				goto done
				x = 5
				::done:: return x
				""", 1);

		[TestMethod]
		public void GlobalNameIsAnOrdinaryField()
			=> TestCode("local root = _ENV; _G = {}; x = 7; return root.x, _G.x", 7, null);

		[TestMethod]
		public void EnvironmentCanHoldANonTable()
			=> TestCode("_ENV = false; return _ENV", false);

		[TestMethod]
		public void ChunkEnvironmentCanBeReassigned()
			=> TestCode("local root = _ENV; _ENV = {x = 3}; x = x + 1; return x, root.x, _G", 4, null, null);

		[TestMethod]
		public void ClosuresCaptureSeparateBindingsInOneBlock()
			=> TestCode("""
				local _ENV = { x = 1 }
				local function read() return x end
				_ENV = { x = 2 }
				local _ENV = { x = x + 1 }
				return read(), x
				""", 2, 3);

		[TestMethod]
		public void LocalEnvironmentShadowsParameterAfterInitializer()
			=> TestCode("""
				local function read(_ENV)
					local function earlier() return x end
					local _ENV = { x = x + 1 }
					return earlier(), x
				end
				return read({x = 5})
				""", 5, 6);

		[TestMethod]
		public void LocalFunctionShadowsOuterBinding()
			=> TestCode("""
				local function read() return 1 end
				local result
				do
					local _ENV = { x = 2 }
					local function read() return x end
					result = read()
				end
				return read(), result
				""", 1, 2);

		[TestMethod]
		public void LocalEnvironmentPreservesClrPackage()
			=> TestCode("local _ENV = {}; return clr.System.Math.Abs(-2)", 2);

		[TestMethod]
		[DataRow("goto done; local x; ::done:: return x")]
		[DataRow("local x; goto done; local x; ::done:: return x")]
		[DataRow("do local y; goto done end; local x; ::done:: return x")]
		[DataRow("goto done; local function f() end; ::done:: return f")]
		[DataRow("repeat goto done; local x; ::done:: until x")]
		[DataRow("goto done; do ::done:: end")]
		[DataRow("goto done; local function f() ::done:: end")]
		[DataRow("::done:: ::done::")]
		[DataRow("::done:: do ::done:: end")]
		public void InvalidGotoIsAParseError(string code)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "goto.lua", null));
		}

		[TestMethod]
		public void TrailingLabelsAreOutsideLocalScope()
			=> TestCode("do goto done; local x; ::done:: ; ::more:: ; end return 1", 1);

		[TestMethod]
		public void SiblingBlocksCanReuseLabels()
			=> TestCode("""
				local n = 0
				do goto done; n = 5; ::done:: n = n + 1 end
				do goto done; n = 6; ::done:: n = n + 2 end
				return n
				""", 3);
	}
}
