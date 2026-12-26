using Microsoft.VisualStudio.TestTools.UnitTesting;
using Neo.IronLua;

namespace LuaDLR.Test
{
	[TestClass]
	public class MathRandomTests : TestHelper
	{
		[TestMethod]
		public void HugeIsPositiveInfinity()
			=> TestCode("return math.huge, math.type(math.huge), math.huge == 1/0", double.PositiveInfinity, "float", true);

		// Exact sequences from stock Lua 5.4.9 with 64-bit integers and doubles.
		[TestMethod]
		public void ZeroSeedMixesFloatAndInclusiveIntegerDraws()
		{
			using var lua = new Lua();
			var result = lua.CreateEnvironment().DoChunk("""
				local r = math.random
				local x,y = math.randomseed(0)
				return r(), x, y, r(0), r(1,1), r(5), r(-30,20), r(0)
				""", "random.lua");
			// TestResult rounds floating point values to three decimal places.
			CollectionAssert.AreEqual(new object[] { 0.2469118419609948, 0, 0, 4331835599999590920L, 1, 5, -7, 7965804023693400120L }, result.Values);
		}

		[TestMethod]
		public void WideIntervalsAndRejectionSamplingKeepTheSequence()
			=> TestCode("""
				local r, seed = math.random, math.randomseed
				local lo, hi = math.mininteger, math.maxinteger
				local x,y = seed(-1,9007199254740993)
				return x, y, r(0), r(lo,hi), r(lo,0), r(hi-31,hi), r(lo,lo), r('0x10'), r('-3.0','8'), r(0)
				""", -1, 9007199254740993L, -3065112602716392546L, -3443328414667778554L,
				-4605781365165066080L, 9223372036854775780L, long.MinValue, 13, -1, 6064916169639307722L);

		[TestMethod]
		public void SeedAcceptsFullWidthValuesOptionalNilAndExtraArguments()
		{
			TestCode("return math.randomseed('0x10', nil, 42)", 16, 0);
			TestCode("return math.randomseed('9223372036854775807', '-9007199254740993', false)", long.MaxValue, -9007199254740993L);
			TestCode("""
				local x,y = math.randomseed(math.mininteger, math.maxinteger)
				return x, y, math.random(0), math.random(0)
				""", long.MinValue, long.MaxValue, 4931236310698186802L, -5269128617991843719L);
		}

		[TestMethod]
		public void AutomaticSeedsCanBeReplayed()
			=> TestCode("""
				local seed, r = math.randomseed, math.random
				local t = table.pack(seed())
				local n = r(0)
				seed(t[1],t[2])
				return t.n, math.type(t[1]), math.type(t[2]), n == r(0), math.type(r()), math.type(r(1))
				""", 2, "integer", "integer", true, "float", "integer");

		[TestMethod]
		[DataRow("nil", "bad argument #1 to 'math.random' (number expected, got nil)")]
		[DataRow("1, nil", "bad argument #2 to 'math.random' (number expected, got nil)")]
		[DataRow("false", "bad argument #1 to 'math.random' (number expected, got boolean)")]
		[DataRow("'abc'", "bad argument #1 to 'math.random' (number expected, got string)")]
		[DataRow("math.huge", "bad argument #1 to 'math.random' (number has no integer representation)")]
		[DataRow("1, 2.1", "bad argument #2 to 'math.random' (number has no integer representation)")]
		[DataRow("-1", "bad argument #1 to 'math.random' (interval is empty)")]
		[DataRow("4, 3", "bad argument #1 to 'math.random' (interval is empty)")]
		[DataRow("1, 2, 3", "wrong number of arguments")]
		public void FailedDrawConsumesOneValue(string args, string error)
			=> TestCode($"""
				math.randomseed(42)
				local ok, err = pcall(math.random, {args})
				return ok, err, math.random(0)
				""", false, error, 8333941968102511665L);

		[TestMethod]
		[DataRow("nil", 1, "number expected, got nil")]
		[DataRow("-0.1", 1, "number has no integer representation")]
		[DataRow("1, {}", 2, "number expected, got table")]
		[DataRow("1, 0x1p63", 2, "number has no integer representation")]
		public void FailedSeedLeavesTheGeneratorAlone(string args, int index, string reason)
			=> TestCode($"""
				math.randomseed(42)
				local ok, err = pcall(math.randomseed, {args})
				return ok, err, math.random(0)
				""", false, $"bad argument #{index} to 'math.randomseed' ({reason})", -1276290044721465627L);

		[TestMethod]
		public void DynamicKeysSelectTheSameFunctionsAsDotSyntax()
			=> TestCode("""
				local function get(name) return math[name] end
				local r, seed = get("random"), get("randomseed")
				seed(-12,87)
				return r == math.random, seed == math.randomseed, get("pi") == math.pi,
				       r(9), r(9), r(9), r(9), r(9), r(9), r(9), r(9), r(9), r(9), r(0)
				""", true, true, true, 3, 2, 4, 5, 8, 2, 2, 8, 5, 7, 1362694600839424453L);

		[TestMethod]
		public void ColonCallsSupplyTheMathReceiver()
			=> TestCode("""
				math.randomseed(42)
				local draw = pcall(function() math:random() end)
				local seed = pcall(function() math:randomseed(1) end)
				local ok, err = pcall(function() math:random(1,2) end)
				return draw, seed, ok, err, math.random(0)
				""", false, false, false, "wrong number of arguments", -8358531260401861301L);

		[TestMethod]
		public void MixedIntervalsMatchSixThousandStockDraws()
			=> TestCode("""
				local r, sum = math.random, 0
				math.randomseed(7,-13)
				for i=1,1000 do
					sum = sum ~ r(0) ~ r(math.mininteger,0) ~ r(math.mininteger,math.maxinteger)
					sum = sum ~ r(1,i) ~ r(1,0x4000000000000001) ~ r(-4503599627370496,4503599627370496)
				end
				return sum
				""", -5216801834867777795L);

		[TestMethod]
		public void SavedFunctionsKeepTheirOwnStateAcrossEnginesAndChunks()
		{
			using var lua = new Lua();
			using var other = new Lua();
			var first = lua.CreateEnvironment();
			var second = other.CreateEnvironment();
			second["draw"] = first.DoChunk("math.randomseed(42) return math.random", "first.lua")[0];
			TestResult(second.DoChunk("math.randomseed(100,33) return draw(0), math.random(0)", "second.lua"),
				-1276290044721465627L, -361862440700157092L);
			TestResult(first.DoChunk("return require('math')['random'](0)", "again.lua"), 8333941968102511665L);
		}
	}
}
