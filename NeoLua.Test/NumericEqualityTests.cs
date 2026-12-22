using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class NumericEqualityTests : TestHelper
	{
		[TestMethod]
		[DataRow("9007199254740991", "9007199254740991.0", true)]
		[DataRow("9007199254740992", "9007199254740992.0", true)]
		[DataRow("9007199254740993", "9007199254740992.0", false)]
		[DataRow("-9007199254740993", "-9007199254740992.0", false)]
		[DataRow("9007199254740994", "9007199254740994.0", true)]
		[DataRow("9223372036854775807", "9223372036854775808.0", false)]
		[DataRow("-9223372036854775807 - 1", "-9223372036854775808.0", true)]
		[DataRow("-9223372036854775807", "-9223372036854775808.0", false)]
		[DataRow("1", "1.5", false)]
		[DataRow("0", "-0.0", true)]
		[DataRow("0", "0/0", false)]
		[DataRow("1", "1/0", false)]
		[DataRow("-1", "-1/0", false)]
		public void MixedNumericEqualityIsExact(string integer, string number, bool equal)
		{
			TestCode($$"""
				return ({{integer}}) == ({{number}}), ({{number}}) == ({{integer}}),
				       ({{integer}}) ~= ({{number}}), ({{number}}) ~= ({{integer}})
				""", equal, equal, !equal, !equal);
			TestCode($$"""
				local function compare(x, y)
					return x == y, x ~= y
				end
				local i, f = {{integer}}, {{number}}
				local a, b = compare(i, f)
				return a, b, compare(f, i)
				""", equal, !equal, equal, !equal);
			TestCode($$"""
				local i, f = {{integer}}, {{number}}
				return rawequal(i, f), rawequal(f, i)
				""", equal, equal);
		}

		[TestMethod]
		public void RawEqualityComparesNumbersByValue()
			=> TestCode("return rawequal(1, 1.0), rawequal(1.0, 1), rawequal(1, '1')", true, true, false);

		[TestMethod]
		public void RawEqualityUsesStringContent()
			=> TestCode("return rawequal('te' .. 'st', 'test'), rawequal('test', 'Test')", true, false);

		[TestMethod]
		public void RawEqualityRejectsNaNEvenForTheSameValue()
			=> TestCode("local n = 0/0; return rawequal(n, n), n == n, n ~= n", false, false, true);

		[TestMethod]
		public void RawEqualityBypassesTableMetamethods()
		{
			TestCode("""
				local mt = { __eq = function() error("unexpected __eq") end }
				local a, b = setmetatable({}, mt), setmetatable({}, mt)
				return rawequal(a, a), rawequal(a, b), rawequal(nil, nil), rawequal(nil, false)
				""", true, false, true, false);
		}

		[TestMethod]
		public void FloatingLeftOperandStillRunsFirst()
		{
			TestCode("""
				local trace = ""
				local function f() : double
					trace = trace .. "f"
					return 9007199254740992.0
				end
				local function i() : long
					trace = trace .. "i"
					return 9007199254740993
				end
				return f() == i(), i() ~= f(), trace
				""", false, true, "fiif");
		}

		[TestMethod]
		public void UnsignedStoragePreservesIntegerPrecision()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["u"] = 9007199254740993UL;
			env["max"] = ulong.MaxValue;
			TestResult(env.DoChunk("""
				local i, f = 9007199254740992, 9007199254740992.0
				return u == i, i == u, u == f, f == u, max == -1, max == 18446744073709551616.0,
				       rawequal(u, i), rawequal(u, 9007199254740993), rawequal(u, f)
				""", "test.lua"), false, false, false, false, false, false, false, true, false);
		}

		[TestMethod]
		public void DynamicNumericEqualityDoesNotRoundToSinglePrecision()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["f"] = 16777216f;
			TestResult(env.DoChunk("""
				local function compare(x,y) return x == y, x ~= y, rawequal(x,y) end
				local a,b,c = compare(f,16777217)
				return a,b,c,compare(16777216,f)
				""", "test.lua"), false, true, false, true, false, true);
		}
	}
}
