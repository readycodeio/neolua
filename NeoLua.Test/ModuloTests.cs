using System;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class ModuloTests : TestHelper
	{
		[TestMethod]
		public void NumericLiteralsFollowFloorDivision()
		{
			TestCode("return -7 % 3, 7 % -3, -7 % -3, 7 % 3, -6 % 3, 6 % -3", 2, -2, -1, 1, 0, 0);
			TestCode("return -7.5 % 3, 7 % -2.5, -7.5 % -3", 1.5, -0.5, -1.5);
		}

		[TestMethod]
		public void DynamicOperandsKeepTheirNumericTypes()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["i"] = int.MinValue;
			env["l"] = long.MinValue;
			env["a"] = (sbyte)-7;
			env["b"] = (sbyte)3;
			env["s"] = (short)-7;
			env["t"] = (short)3;
			env["f"] = -7.5f;
			TestResult(env.DoChunk("""
				local function m(x, y) return x % y end
				return m(-7, 3), m(7, -3), m(-7.5, 3), m(a, b), m(s, t), m(f, 3),
				       m(i, -1), m(l, -1), m(l, 3), m(1, l)
				""", "test.lua"), 2, -2, 1.5, (sbyte)-7 % (sbyte)3, (short)-7 % (short)3, 1.5f, 0, 0L, 1L, long.MinValue + 1);
		}

		[TestMethod]
		public void IntegerZeroRaisesALuaError()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local ok, err = pcall(function() return 7 % 0 end)
				return ok, tostring(err)
				""", "test.lua");
			Assert.AreEqual(2, result.Values.Length);
			Assert.IsFalse((bool)result[0]);
			StringAssert.EndsWith((string)result[1], "attempt to perform 'n%0'");
		}

		[TestMethod]
		public void FloatingModuloPreservesSignedZeroAndHandlesNonFiniteOperands()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["inf"] = double.PositiveInfinity;
			var result = env.DoChunk("return -6.0 % 3, 7.0 % 0, 7 % inf, -7 % inf, inf % 3", "test.lua");
			TestResult(result, -0.0, double.NaN, 7.0, double.PositiveInfinity, double.NaN);
			Assert.IsTrue(double.IsNegative((double)result[0]));
		}

		[TestMethod]
		public void OperandsAreEvaluatedOnceInOrder()
		{
			TestCode("""
				local calls = ""
				local function arg(label, value) : int
					calls = calls .. label
					return value
				end
				return arg("a", -7) % arg("b", 3), calls
				""", -7 % 3, "ab");
		}

		[TestMethod]
		public void HostAndTableOperatorsAndFmodKeepTheirOwnSemantics()
		{
			using var lua = new Lua();
			var env = lua.CreateEnvironment();
			env["host"] = new Host();
			TestResult(env.DoChunk("""
				local t = setmetatable({}, { __mod = function(a, b) return -b end })
				return host % 3, t % 3, math.fmod(-7, 3)
				""", "test.lua"), -42, -3, -1);
		}

		public sealed class Host
		{
			public static int operator %(Host left, int right) => -42;
		}
	}
}
