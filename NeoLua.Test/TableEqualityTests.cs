using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace LuaDLR.Test
{
	[TestClass]
	public class TableEqualityTests : TestHelper
	{
		[TestMethod]
		public void RightHandlerReceivesOriginalOperandOrder()
		{
			TestCode("""
				local left, right = {}, {}
				local calls = 0
				setmetatable(right, {__eq = function(a, b)
					calls = calls + 1
					return rawequal(a, left) and rawequal(b, right)
				end})
				local function compare(a, b) return a == b, a ~= b end
				local eq, ne = compare(left, right)
				local reverse, reverseNe = compare(right, left)
				return eq, ne, reverse, reverseNe, calls
				""", true, false, false, true, 4);
		}

		[TestMethod]
		public void TypedTablesUseTheRightHandler()
		{
			TestCode("""
				local a : table = {}
				local b : table = {}
				setmetatable(b, {__eq = function() return true end})
				return a == b, a ~= b
				""", true, false);
		}

		[TestMethod]
		public void IdentityWinsAndFalseDoesNotFallThrough()
		{
			TestCode("""
				local calls = ""
				local a = setmetatable({}, {__eq = function() calls = calls .. "L"; return false end})
				local b = setmetatable({}, {__eq = function() calls = calls .. "R"; return true end})
				return a == a, b ~= b, a == b, b == a, calls
				""", true, false, false, true, "LR");
		}

		[TestMethod]
		public void FirstReturnUsesLuaTruthinessOnEitherSide()
		{
			TestCode("""
				local a, b = {}, {}
				local function check(value)
					setmetatable(b, {__eq = function() return value, true end})
					return a == b, b == a
				end
				local x, y = check(0)
				local s, t = check("")
				return x, y, s, t, check(nil)
				""", true, true, true, true, false, false);
		}

		[TestMethod]
		public void EqualityLooksUpHandlersWithoutIndexMetamethods()
		{
			TestCode("""
				local calls = 0
				local mt = setmetatable({}, {__index = function()
					calls = calls + 1
					return function() return false end
				end})
				local a = setmetatable({}, mt)
				local b = setmetatable({}, {__eq = function() return true end})
				return a == b, calls
				""", true, 0);
		}

		[TestMethod]
		public void NonCallableLeftHandlerRaisesInsteadOfFallingBack()
		{
			TestCode("""
				local a = setmetatable({}, {__eq = false})
				local b = setmetatable({}, {__eq = function() return true end})
				local ok = pcall(function() return a == b end)
				return ok
				""", false);
		}

		[TestMethod]
		public void FieldAssignmentDoesNotInvokeTableEquality()
		{
			TestCode("""
				local calls = 0
				local old = setmetatable({}, {__eq = function() calls = calls + 1; return true end})
				local new = {}
				local holder = {field = old}
				holder.field = new
				local first = rawequal(holder.field, new)
				holder.field = old
				return first, rawequal(holder.field, old), calls
				""", true, true, 0);
		}
	}
}
