using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class CloseLocalTests : TestHelper
	{
		private const string Helpers = """
			local trace = ''
			local function resource(name)
				return setmetatable({name = name}, {
					__close = function(self, reason)
						trace = trace .. self.name .. (reason or '')
						if self.fail then error('cleanup', 0) end
					end
				})
			end

			""";

		[TestMethod]
		[DataRow("local a <close>, b <close> = nil, false")]
		[DataRow("local a <unknown> = nil")]
		[DataRow("local a <close> = nil; a = false")]
		[DataRow("local a <close>; local function set() a = nil end")]
		[DataRow("local a <close>; function a() end")]
		[DataRow("local a <close>; b, a = 1, nil")]
		[DataRow("goto done; local a <close>; ::done:: return a")]
		[DataRow("do (x = nil) end")]
		[DataRow("do break end")]
		public void InvalidDeclarationOrAssignmentIsAParseError(string code)
		{
			using var lua = new Lua();
			Assert.ThrowsExactly<LuaParseException>(() => lua.CompileChunk(code, "close.lua", null));
		}

		[TestMethod]
		public void MixedDeclarationAllowsMutationAndShadowing()
			=> TestCode(Helpers + """
				local function values() return 1, resource('A'), 2 end
				do
					local x, a <close>, y = values()
					a.name = a.name .. (x + y)
					local a = a
					a = nil
					local b <close> = resource('B')
					local c <close>
					local d <close> = false
				end
				return trace
				""", "BA3");

		[TestMethod]
		public void ReturnValuesAreEvaluatedBeforeCleanup()
			=> TestCode(Helpers + """
				local function f()
					local a <close> = resource('A')
					do
						local b <close> = resource('B')
						return trace, nil, 2, nil
					end
				end
				local x, y, z, t = f()
				return trace, x, y, z, t
				""", "BA", "", null, 2, null);

		[TestMethod]
		public void BreakLeavesDoAndItsEnclosingLoop()
			=> TestCode(Helpers + """
				for i = 1, 2 do
					local a <close> = resource('A')
					do local b <close> = resource('B'); break end
					trace = trace .. 'wrong'
				end
				return trace
				""", "BA");

		[TestMethod]
		public void RepeatConditionRunsBeforeCleanup()
			=> TestCode(Helpers + """
				local n = 0
				repeat
					n = n + 1
					local a <close> = resource('A')
				until n == 3 or (a.name == 'A' and trace ~= '')
				return trace
				""", "AA");

		[TestMethod]
		public void JumpsCloseOnlyExitedBindings()
			=> TestCode(Helpers + """
				do
					local a <close> = resource('A')
					local n = 0
					::again::
					n = n + 1
					local b <close> = resource('B')
					if n < 3 and trace == '' then goto again end
					do local c <close> = resource('C'); goto done end
					local skipped <close> = resource('wrong')
					::done::
				end
				return trace
				""", "BCBA");

		[TestMethod]
		public void CleanupFailureReplacesPendingErrorForOuterBindings()
			=> TestCode(Helpers + """
				local ok, err = pcall(function()
					local a <close> = resource('A')
					local b <close> = resource('B')
					b.fail = true
					error('body', 0)
				end)
				return ok, err, trace
				""", false, "cleanup", "BbodyAcleanup");

		[TestMethod]
		[DataRow(false, "HbodyBhandledAhandled")]
		[DataRow(true, "HbodyBhandledHcleanupAhandled")]
		public void MessageHandlerRunsBeforeEachUnwind(bool fail, string expected)
			=> TestCode(Helpers + $$"""
				local ok, err = xpcall(function()
					local a <close> = resource('A')
					local b <close> = resource('B')
					b.fail = {{(fail ? "true" : "false")}}
					error('body', 0)
				end, function(e)
					trace = trace .. 'H' .. e
					return 'handled'
				end)
				return ok, err, trace
				""", false, "handled", expected);

		[TestMethod]
		[DataRow("nil")]
		[DataRow("false")]
		[DataRow("{}")]
		public void NestedCallsRestoreTheOuterHandlerResult(string result)
			=> TestCode(Helpers + $$"""
				local expected = {{result}}
				local seen = 'unset'
				local ok, err = xpcall(function()
					local a <close> = setmetatable({}, {__close = function(_, e) seen = e end})
					local b <close> = setmetatable({}, {__close = function(_, e)
						xpcall(function() local c <close> = resource('C'); error('inner', 0) end,
							function() return 'nested' end)
						pcall(function() local d <close> = resource('D'); error('plain', 0) end)
					end})
					error('body', 0)
				end, function() return expected end)
				return ok, rawequal(err, expected), rawequal(seen, expected), trace, clr.exception
				""", false, true, true, "CnestedDplain", null);

		[TestMethod]
		public void HandledFailureDoesNotLeakIntoNextIteration()
			=> TestCode(Helpers + """
				for i = 1, 2 do
					do
						local a <close> = resource('A')
						if i == 1 then error('body', 0) end
					end(function(e) trace = trace .. '!' end)
				end
				return trace
				""", "Abody!A");

		[TestMethod]
		public void CleanupFailureCancelsReturn()
			=> TestCode(Helpers + """
				local ok, err = pcall(function()
					local a <close> = resource('A')
					local b <close> = resource('B')
					b.fail = true
					return 1
				end)
				return ok, err, trace
				""", false, "cleanup", "BAcleanup");

		[TestMethod]
		public void FailedValidationDoesNotActivateBinding()
			=> TestCode(Helpers + """
				local ok = pcall(function()
					local a <close> = resource('A')
					local b <close> = {}
					trace = 'wrong'
				end)
				return ok, string.sub(trace, 1, 1)
				""", false, "A");

		[TestMethod]
		public void ParenthesizedCallCanStartDoBlock()
			=> TestCode("local n = 0; do (function() n = 1 end)() end return n", 1);
	}
}
