using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class MathResultTests : TestHelper
	{
		[TestMethod]
		public void AbsPreservesTheSignedIntegerDomain()
			=> TestCode("""
				local f = math.abs
				return f(math.mininteger), f(-9007199254740993), f(-3), f(-3.0), f("-3")
				""", long.MinValue, 9007199254740993L, 3, 3.0, 3.0);

		[TestMethod]
		public void RoundingReturnsIntegersOnlyInsideTheSignedRange()
			=> TestCode("""
				return math.floor(-1.25), math.ceil(-1.25), math.floor(math.maxinteger),
				       math.ceil(-0x1p63), math.floor(0x1p63), math.ceil(1/0)
				""", -2, -1, long.MaxValue, long.MinValue, 9223372036854775808.0, double.PositiveInfinity);

		[TestMethod]
		public void ModfTruncatesTowardZeroAndAlwaysReturnsAFloatingFraction()
		{
			TestCode("return math.modf(-0.25)", 0, -0.25);
			TestCode("return math.modf(math.maxinteger)", long.MaxValue, 0.0);
			TestCode("return math.modf(-1/0)", double.NegativeInfinity, 0.0);
			TestCode("return math.modf(0/0)", double.NaN, double.NaN);
		}

		[TestMethod]
		public void FmodHandlesIntegerOverflowAndDistinguishesFloatingZero()
			=> TestCode("""
				local f = math.fmod
				local ok = pcall(f, 1, 0)
				return f(math.mininteger,-1), f(-9007199254740993,4), f(7,-3.0), ok, f(1,0.0)
				""", 0, -1, 1.0, false, double.NaN);

		[TestMethod]
		public void ExtremaComparePreciselyAndKeepTheFirstEqualValue()
			=> TestCode("""
				local min,max = math.min,math.max
				local i,f = 9007199254740993,9007199254740992.0
				return min(i,f), max(f,i), min(2,2.0), max(2.0,2), min(0/0,1), max(-1/0)
				""", 9007199254740992.0, 9007199254740993L, 2, 2.0, double.NaN, double.NegativeInfinity);

		[TestMethod]
		public void ExtremaUseLuaLessThanWithoutConvertingTheWinner()
			=> TestCode("""
				local mt = {__lt = function(a,b) return a.k < b.k end}
				local a,b = setmetatable({k=1},mt), setmetatable({k=2},mt)
				return math.min("2","10"), math.max("2","10"), math.min(b,a) == a, math.max(a,b) == b
				""", "10", "2", true, true);

		[TestMethod]
		public void InvalidArgumentsAreNotConvertedToNumbers()
			=> TestCode("""
				local function ok(...) return (pcall(...)) end
				return ok(math.abs,false), ok(math.ceil,nil), ok(math.floor,{}), ok(math.fmod,7),
				       ok(math.min,1,nil,2), ok(math.max), ok(math.tointeger)
				""", false, false, false, false, false, false, false);

		[TestMethod]
		public void ToIntegerReturnsOneNilForInvalidValuesAndRejectsRounding()
			=> TestCode("""
				local f = math.tointeger
				return f("9223372036854775807"), f("0x10"), f(-0x1p63), f(0x1p63), f(-3.5), f(false), f(nil)
				""", long.MaxValue, 16, long.MinValue, null, null, null, null);

		[TestMethod]
		public void TypedClrCallersKeepTheirSignatures()
		{
			double x = LuaLibraryMath.floor(1.5);
			double y = LuaLibraryMath.max(new[] { -1.5, 2.0 });
			Assert.AreEqual(1.0, x);
			Assert.AreEqual(2.0, y);
		}
	}
}
