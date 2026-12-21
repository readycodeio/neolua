using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class EqualityTests : TestHelper
	{
		[TestMethod]
		[DataRow("'table'", "{}")]
		[DataRow("42", "{}")]
		[DataRow("'1'", "1")]
		[DataRow("'true'", "true")]
		[DataRow("'function'", "function() end")]
		[DataRow("'thread'", "coroutine.create(function() end)")]
		[DataRow("false", "nil")]
		[DataRow("0", "nil")]
		public void DynamicEqualityIsSymmetric(string left, string right)
		{
			TestCode($$"""
				local function different(a, b)
					return not (a == b) and a ~= b
				end
				local x, y = {{left}}, {{right}}
				return different(x, y), different(y, x), different(x, x), different(y, y)
				""", true, true, false, false);
		}

		[TestMethod]
		public void StaticEqualityPreservesEvaluationOrderAndSideEffects()
		{
			TestCode("""
				local trace = ""
				local function left() : string
					trace = trace .. "L"
					return "1"
				end
				local function right() : int
					trace = trace .. "R"
					return 1
				end
				local equal = left() == right()
				local different = right() ~= left()
				return equal, different, trace
				""", false, true, "LRRL");
		}

		[TestMethod]
		public void TableEqualityOnlyInvokesMetamethodForTwoTables()
		{
			TestCode("""
				local calls = 0
				local mt = { __eq = function() calls = calls + 1; return true end }
				local a, b = setmetatable({}, mt), setmetatable({}, mt)
				local function check(x, y, expected)
					assert((x == y) == expected)
					assert((x ~= y) ~= expected)
				end
				check(a, "hello", false)
				check(a, 1, false)
				check(a, a, true)
				check(a, b, true)
				check(a, nil, false)
				check(a, b, true)
				return calls
				""", 4);
		}

		[TestMethod]
		public void NumbersAndHostOperatorsStillCompareByValue()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new HostValue();
			TestResult(env.DoChunk("return 1 == 1.0, 1.0 ~= 1, host == 42, host ~= 42", "test.lua"),
				true, false, true, false);
		}

		[TestMethod]
		public void RuntimeNilKeepsHostDefinedEquality()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new NilComparable();
			TestResult(env.DoChunk("local function compare(a, b) return a == b, a ~= b end; return compare(host, nil)", "test.lua"),
				true, false);
		}

		public sealed class NilComparable
		{
			public static bool operator ==(NilComparable host, object other) => other is null;
			public static bool operator !=(NilComparable host, object other) => !(host == other);
			public override bool Equals(object obj) => ReferenceEquals(this, obj);
			public override int GetHashCode() => base.GetHashCode();
		}

		[TestMethod]
		public void TwoTypedNilReferencesAreEqual()
		{
			TestCode("local a : string = nil; local b : thread = nil; return a == b, a ~= b", true, false);
		}

		public sealed class HostValue
		{
			public static bool operator ==(HostValue host, int other) => other == 42;
			public static bool operator !=(HostValue host, int other) => !(host == other);
			public override bool Equals(object obj) => ReferenceEquals(this, obj);
			public override int GetHashCode() => base.GetHashCode();
		}
	}
}
