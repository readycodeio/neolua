using Microsoft.VisualStudio.TestTools.UnitTesting;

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
		public void BoundMethodKeepsItsClrTargetAndReceivesTheTableAsArgument()
			=> TestCode("""
				local list = clr.System.Collections.ArrayList()
				local t = { add = list.Add }
				t:add()
				t.add('saved')
				list:Add('direct')
				return list[0] == t, list[1], list[2]
				""", true, "saved", "direct");

		[TestMethod]
		public void CallableTableReceivesItselfThenTheReceiver()
			=> TestCode("""
				local t = {}
				t.fn = setmetatable({}, { __call = function(f, self, x) return f == t.fn, self == t, x end })
				return t:fn(42)
				""", true, true, 42);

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
