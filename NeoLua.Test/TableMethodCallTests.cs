using System.Collections;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableMethodCallTests : TestHelper
	{
		[TestMethod]
		[DataRow("{ fn = sb.Append }")]
		[DataRow("setmetatable({}, { __index = { fn = sb.Append } })")]
		[DataRow("setmetatable({}, { __index = function() return sb.Append end })")]
		public void SavedClrMethodReceivesTableJustLikeExplicitCall(string setup)
			=> TestCode($$"""
				local sb = clr.System.Text.StringBuilder('a')
				local t = {{setup}}
				local explicit = pcall(function() t.fn(t, 'b') end)
				local implicit = pcall(function() t:fn('b') end)
				return explicit, implicit, sb:ToString()
				""", false, false, "a");

		[TestMethod]
		public void SavedMethodRequiresItsClrReceiverBeforeTheTableArgument()
			=> TestCode("""
				local list = clr.System.Collections.ArrayList()
				local t = { add = list.Add }
				local ok = pcall(function() t:add() end)
				t.add(list, t)
				t.add(list, 'saved')
				list:Add('direct')
				return ok, list[0] == t, list[1], list[2]
				""", false, true, "saved", "direct");

		[TestMethod]
		public void HostBoundMethodStillReceivesTheTableAsAnArgument()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			var list = new ArrayList();
			env["add"] = new LuaMethod(list, typeof(ArrayList).GetMethod(nameof(ArrayList.Add)));
			var result = env.DoChunk("local t = { add = add } t:add() return t", "bound.lua");
			Assert.AreSame(result[0], list[0]);
		}

		[TestMethod]
		public void CallableTableReceivesItselfThenTheReceiver()
			=> TestCode("""
				local t = {}
				t.fn = setmetatable({}, { __call = function(f, self, x) return f == t.fn, self == t, x end })
				return t:fn(42)
				""", true, true, 42);

		[TestMethod]
		[DataRow("t")]
		[DataRow("t, 42")]
		public void ParenthesizedVarargsUseFirstValueAsReceiver(string inputs)
			=> TestCode($$"""
				local t = {}
				function t:f(x) return self == t, x end
				local function g(...) return (...):f(42) end
				return g({{inputs}})
				""", true, 42);

		[TestMethod]
		[DataRow("1, 2", 1)]
		[DataRow("", null)]
		public void ParenthesizedVarargsSupplyExactlyOneArgument(string inputs, object first)
			=> TestCode($$"""
				local t = {}
				function t:f(...) return select('#', ...), ... end
				local function g(...) return t:f((...)) end
				return g({{inputs}})
				""", 1, first);

		[TestMethod]
		public void UnparenthesizedVarargsStillExpand()
			=> TestCode("""
				local t = {}
				function t:f(...) return select('#', ...), ... end
				local function g(...) return t:f(...) end
				return g(1, 2)
				""", 2, 1, 2);

		[TestMethod]
		public void ParenthesizedVarargsSelectOneValueBeforeIndexingAndReturning()
			=> TestCode("""
				local function head(...) return (...) end
				local function first(...) return (...)[1], head(...) end
				local t = { 7 }
				local value, selected, extra = first(t, 2)
				return value, selected == t, extra
				""", 7, true, null);

		[TestMethod]
		public void SingleResultAssignmentUnwrapsNil()
			=> TestCode("""
				local t = {}
				function t:read() return nil, 'eof' end
				local result = t:read()
				return result == nil
				""", true);

		[TestMethod]
		public void NonCallableFieldIsAnError()
			=> TestCode("""
				local t = { f = 42 }
				local ok = pcall(function() return t:f() end)
				return ok
				""", false);

		[TestMethod]
		public void LookupPrecedesArgumentsAndEvaluatesReceiverOnce()
			=> TestCode("""
				local trace = ''
				local t = setmetatable({}, { __index = function()
					trace = trace .. 'lookup;'
					return function(self, x, y) return trace, x, y end
				end })
				local function receiver() trace = trace .. 'receiver;' return t end
				local function arguments() trace = trace .. 'args;' return 2, 3 end
				return receiver():fn(arguments())
				""", "receiver;lookup;args;", 2, 3);
	}
}
